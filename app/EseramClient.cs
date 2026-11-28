// ESERAMair REST API クライアント
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

public class EseramResponse
{
    public int Status;
    public byte[] Bytes;
    public string Text { get { return Encoding.UTF8.GetString(Bytes); } }
    public bool Ok { get { return Status >= 200 && Status < 300; } }
}

public class EseramClient
{
    public string BaseUrl;
    public int TimeoutMs = 20000;

    public const string ReqFile = "AIRFRAME.REQ";
    public const string StsFile = "AIRFRAME.STS";
    public const string BinFile = "AIRFRAME.BIN";

    static EseramClient()
    {
        ServicePointManager.Expect100Continue = false;   // Pico の簡易サーバー向け
    }

    // "192.168.1.50" / "192.168.1.50:8080" / "http://eseram.local:8080/" のどれでも可
    public EseramClient(string host)
    {
        string h = (host ?? "").Trim();
        if (h.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) h = h.Substring(7);
        h = h.TrimEnd('/');
        if (h.Length == 0) throw new Exception("ESERAMair のアドレスを入力してください");
        if (h.IndexOf(':') < 0) h += ":8080";
        BaseUrl = "http://" + h;
    }

    public EseramResponse Request(string method, string path, byte[] body)
    {
        var req = (HttpWebRequest)WebRequest.Create(BaseUrl + path);
        req.Method = method;
        req.Timeout = TimeoutMs;
        req.ReadWriteTimeout = TimeoutMs;
        req.KeepAlive = false;          // 同時に 1 リクエストしか受け付けないため
        if (body != null)
        {
            req.ContentType = "application/octet-stream";
            req.ContentLength = body.Length;
            using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
        }
        else if (method != "GET")
        {
            req.ContentLength = 0;
        }
        HttpWebResponse res;
        try { res = (HttpWebResponse)req.GetResponse(); }
        catch (WebException ex)
        {
            res = ex.Response as HttpWebResponse;
            if (res == null)
                throw new Exception(BaseUrl + " が応答しません (" + ex.Message + ")。"
                    + "続くときは ESERAMair の Pico が止まっている可能性があるので、MSX の電源を入れ直してください"
                    + " (MSX のリセットでは Pico は再起動しません)。");
        }
        using (res)
        using (var ms = new MemoryStream())
        {
            res.GetResponseStream().CopyTo(ms);
            return new EseramResponse { Status = (int)res.StatusCode, Bytes = ms.ToArray() };
        }
    }

    static void Check(EseramResponse r, string what)
    {
        if (!r.Ok) throw new Exception(string.Format("{0} に失敗しました (HTTP {1}): {2}", what, r.Status, r.Text));
    }

    public void PutFile(string name, byte[] data)
    {
        Check(Request("POST", "/fat/files/" + name, data), name + " の書き込み");
    }

    public byte[] GetFile(string name)
    {
        var r = Request("GET", "/fat/files/" + name, null);
        return r.Status == 200 ? r.Bytes : null;
    }

    public bool FileExists(string name)
    {
        return Request("GET", "/fat/files/" + name + "?stat=true", null).Status == 200;
    }

    // ファイルのサイズ (なければ 0)
    public long FileSize(string name)
    {
        var r = Request("GET", "/fat/files/" + name + "?stat=true", null);
        if (r.Status != 200) return 0;
        var d = new JavaScriptSerializer().DeserializeObject(r.Text) as Dictionary<string, object>;
        return (d != null && d.ContainsKey("size")) ? Convert.ToInt64(d["size"]) : 0;
    }

    public void DeleteFile(string name)
    {
        Request("DELETE", "/fat/files/" + name, null);
    }

    public List<string> ListFiles()
    {
        var r = Request("GET", "/fat/files", null);
        Check(r, "ファイル一覧の取得");
        var list = new List<string>();
        var arr = new JavaScriptSerializer().DeserializeObject(r.Text) as object[];
        if (arr != null)
            foreach (var o in arr)
            {
                var d = o as Dictionary<string, object>;
                if (d != null && d.ContainsKey("name") && (!d.ContainsKey("type") || (string)d["type"] == "file"))
                    list.Add((string)d["name"]);
            }
        return list;
    }

    public string Status()
    {
        var r = Request("GET", "/fat/status", null);
        Check(r, "状態の取得");
        return r.Text;
    }

    // RAM ディスクの空き (バイト)
    public long FreeSpace()
    {
        string s = Status();
        var d = new JavaScriptSerializer().DeserializeObject(s) as Dictionary<string, object>;
        if (d == null || !d.ContainsKey("free_size")) throw new Exception("ESERAMair の空き容量がわかりません: " + s);
        return Convert.ToInt64(d["free_size"]);
    }

    // ---- MSX の機種 (MSX 側が起動時に AIRFRAME.STS に書く) ----
    public class MsxInfo
    {
        public bool Known;          // AIRFRAME.STS があった
        public bool Msx2Plus;       // V9958
        public string Text;
        public string Describe()
        {
            if (!Known) return "MSX 側はまだ起動していません";
            return Msx2Plus ? "MSX2+ (V9958)" : "MSX2 (V9938)";
        }
    }

    public MsxInfo GetMsxInfo()
    {
        var info = new MsxInfo();
        var b = GetFile(StsFile);
        if (b == null) return info;
        info.Text = Encoding.ASCII.GetString(b).Trim();
        info.Known = info.Text.StartsWith("AIRFRAME ");
        info.Msx2Plus = info.Text.Contains("V9958");
        return info;
    }

    // ---- 表示依頼 (AIRFRAME.REQ) ----
    public class RequestInfo { public int Seq; public string File; public string Text; }

    public RequestInfo GetRequest()
    {
        var info = new RequestInfo();
        var b = GetFile(ReqFile);
        if (b != null)
        {
            info.Text = Encoding.ASCII.GetString(b).Trim();
            var m = Regex.Match(info.Text, @"^AIRFRAME (\d+)(?: SHOW (\S+))?");
            if (m.Success)
            {
                info.Seq = int.Parse(m.Groups[1].Value);
                if (m.Groups[2].Success) info.File = m.Groups[2].Value;
            }
        }
        return info;
    }

    const int FreeMargin = 16 * 1024;   // クラスタの端数などの余裕

    // 画像を送って表示を依頼する。戻り値は ESERAMair 上のファイル名
    //  1. 古い画像ファイルを消す (いま表示中の分は残す: 空きが足りなければそれも消す)
    //  2. 新しい画像を置く
    //  3. 最後に AIRFRAME.REQ を書き換える (MSX はこれを見てから画像を読む)
    // MSX のディスク読み込みと PC からの大きな書き込みが重なると ESERAMair の Pico が止まることが
    // あるので、続けて送るときはアプリ側で間をあける (MainForm の SendGuard)。
    public string Show(byte[] afi)
    {
        var prev = GetRequest();
        int seq = (prev.Seq % 9999) + 1;
        string name = string.Format("AF{0:D4}.AFI", seq);
        DeleteOldPictures(prev.File);
        long free = FreeSpace();
        // 表示中の分を消せば入るときだけ消す (入らないなら消さずに諦める)
        if (free < afi.Length + FreeMargin && prev.File != null && free + FileSize(prev.File) >= afi.Length + FreeMargin)
        {
            DeleteOldPictures(null);
            free = FreeSpace();
        }
        if (free < afi.Length + FreeMargin)
            throw new Exception(string.Format("ESERAMair の空き容量が足りません (空き {0}KB / 必要 {1}KB)。不要なファイルを消してください",
                free / 1024, (afi.Length + FreeMargin) / 1024));
        PutFile(name, afi);
        PutFile(ReqFile, Encoding.ASCII.GetBytes(string.Format("AIRFRAME {0} SHOW {1}\r\n", seq, name)));
        return name;
    }

    // AF0000.AFI 形式の画像ファイルを消す (keep は残す)
    void DeleteOldPictures(string keep)
    {
        foreach (var f in ListFiles())
            if (Regex.IsMatch(f, @"^AF\d{4}\.AFI$", RegexOptions.IgnoreCase) && !string.Equals(f, keep, StringComparison.OrdinalIgnoreCase))
                DeleteFile(f);
    }

    // ---- MSX 側の準備 ----
    static bool IsOurAutoexec(byte[] b)
    {
        return Encoding.ASCII.GetString(b).IndexOf(BinFile, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    // ESERAMair の AUTOEXEC.BAS: "none" = なし / "ours" = このアプリが書いたもの / "other" = ほかのもの
    public string AutoexecState()
    {
        var b = GetFile("AUTOEXEC.BAS");
        if (b == null) return "none";
        return IsOurAutoexec(b) ? "ours" : "other";
    }

    public const string AutoexecText =
        "10 CLEAR 200,&HA000\r\n20 BLOAD \"AIRFRAME.BIN\"\r\n30 DEFUSR=&HA000:A=USR(0)\r\n40 END\r\n";

    // AIRFRAME.BIN と自動起動の AUTOEXEC.BAS を書き込む。
    // ほかの AUTOEXEC.BAS があれば AUTOEXEC.BAK として残す (BAK が既にあれば上書きしない)。
    // 戻り値: 残したら "AUTOEXEC.BAK"、それ以外は null
    public string Setup(byte[] viewerBin)
    {
        string backup = null;
        var cur = GetFile("AUTOEXEC.BAS");
        if (cur != null && !IsOurAutoexec(cur) && !FileExists("AUTOEXEC.BAK"))
        {
            PutFile("AUTOEXEC.BAK", cur);
            backup = "AUTOEXEC.BAK";
        }
        PutFile(BinFile, viewerBin);
        var b = new List<byte>(Encoding.ASCII.GetBytes(AutoexecText));
        b.Add(0x1A);
        PutFile("AUTOEXEC.BAS", b.ToArray());
        return backup;
    }
}
