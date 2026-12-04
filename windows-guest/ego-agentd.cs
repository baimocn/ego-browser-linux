using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

class EgoAgentDaemon {
    static string Token = "";
    static string LogPath = "";
    static readonly object LogLock = new object();
    static readonly object BrowserLock = new object();

    static void Log(string msg) {
        try {
            lock (LogLock) {
                File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff ") + msg + "\r\n", Encoding.UTF8);
            }
        } catch {}
    }

    static string QuoteArg(string arg) {
        if (arg == null) return "\"\"";
        if (arg.Length > 0 && arg.IndexOfAny(new char[] { ' ', '\t', '\n', '\v', '"' }) == -1) {
            return arg;
        }
        StringBuilder sb = new StringBuilder();
        sb.Append('"');
        for (int i = 0; ; i++) {
            int numBackslashes = 0;
            while (i < arg.Length && arg[i] == '\\') {
                i++;
                numBackslashes++;
            }
            if (i == arg.Length) {
                sb.Append('\\', numBackslashes * 2);
                break;
            } else if (arg[i] == '"') {
                sb.Append('\\', numBackslashes * 2 + 1);
                sb.Append('"');
            } else {
                sb.Append('\\', numBackslashes);
                sb.Append(arg[i]);
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    static void EnsureEgoBrowser() {
        lock (BrowserLock) {
            if (Process.GetProcessesByName("ego").Length > 0) return;
            string egoExe = @"C:\Program Files\Citro Labs\ego lite\Application\ego.exe";
            if (!File.Exists(egoExe)) return;
            Log("Starting ego.exe in interactive session...");
            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = egoExe;
            psi.WorkingDirectory = Path.GetDirectoryName(egoExe);
            psi.UseShellExecute = false;
            Process.Start(psi);
            for (int i = 0; i < 30; i++) {
                Thread.Sleep(250);
                if (Process.GetProcessesByName("ego").Length > 0) {
                    Thread.Sleep(1500);
                    return;
                }
            }
        }
    }

    static byte[] ReadStreamAll(Stream s) {
        using (MemoryStream ms = new MemoryStream()) {
            byte[] buf = new byte[16384];
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0) {
                ms.Write(buf, 0, n);
            }
            return ms.ToArray();
        }
    }

    static void SendHttp(NetworkStream ns, int status, string statusText, string contentType, byte[] body) {
        string header = "HTTP/1.1 " + status + " " + statusText + "\r\n" +
                        "Content-Type: " + contentType + "\r\n" +
                        "Content-Length: " + body.Length + "\r\n" +
                        "Connection: close\r\n\r\n";
        byte[] hbytes = Encoding.ASCII.GetBytes(header);
        ns.Write(hbytes, 0, hbytes.Length);
        if (body.Length > 0) {
            ns.Write(body, 0, body.Length);
        }
        ns.Flush();
    }

    static void SendJson(NetworkStream ns, int status, string statusText, object obj) {
        JavaScriptSerializer jss = new JavaScriptSerializer();
        jss.MaxJsonLength = int.MaxValue;
        byte[] body = Encoding.UTF8.GetBytes(jss.Serialize(obj));
        SendHttp(ns, status, statusText, "application/json; charset=utf-8", body);
    }

    static string UrlDecode(string s) {
        if (string.IsNullOrEmpty(s)) return "";
        return Uri.UnescapeDataString(s.Replace("+", " "));
    }

    static Dictionary<string, string> ParseQuery(string q) {
        Dictionary<string, string> res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(q)) return res;
        if (q.StartsWith("?")) q = q.Substring(1);
        foreach (string part in q.Split('&')) {
            if (part.Length == 0) continue;
            int eq = part.IndexOf('=');
            if (eq < 0) res[UrlDecode(part)] = "";
            else res[UrlDecode(part.Substring(0, eq))] = UrlDecode(part.Substring(eq + 1));
        }
        return res;
    }

    static Dictionary<string, object> RunSubprocess(string exePath, string arguments, byte[] stdinBytes, int timeoutMs) {
        ProcessStartInfo psi = new ProcessStartInfo();
        psi.FileName = exePath;
        psi.Arguments = arguments;
        psi.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;

        using (Process proc = Process.Start(psi)) {
            byte[] outBytes = new byte[0];
            byte[] errBytes = new byte[0];
            ManualResetEvent outDone = new ManualResetEvent(false);
            ManualResetEvent errDone = new ManualResetEvent(false);

            ThreadPool.QueueUserWorkItem(_ => {
                try { outBytes = ReadStreamAll(proc.StandardOutput.BaseStream); } catch {}
                outDone.Set();
            });
            ThreadPool.QueueUserWorkItem(_ => {
                try { errBytes = ReadStreamAll(proc.StandardError.BaseStream); } catch {}
                errDone.Set();
            });

            try {
                if (stdinBytes != null && stdinBytes.Length > 0) {
                    proc.StandardInput.BaseStream.Write(stdinBytes, 0, stdinBytes.Length);
                    proc.StandardInput.BaseStream.Flush();
                }
                proc.StandardInput.Close();
            } catch {}

            bool exited = proc.WaitForExit(timeoutMs);
            if (!exited) {
                try { proc.Kill(); } catch {}
                proc.WaitForExit(3000);
            }
            outDone.WaitOne(3000);
            errDone.WaitOne(3000);

            int code = exited ? proc.ExitCode : 124;
            return new Dictionary<string, object> {
                { "exitCode", code },
                { "timedOut", !exited },
                { "stdoutB64", Convert.ToBase64String(outBytes) },
                { "stderrB64", Convert.ToBase64String(errBytes) }
            };
        }
    }

    static void HandleClient(object state) {
        using (TcpClient client = (TcpClient)state) {
            client.ReceiveTimeout = 60000;
            client.SendTimeout = 60000;
            using (NetworkStream ns = client.GetStream()) {
                try {
                    MemoryStream hbuf = new MemoryStream();
                    int matched = 0;
                    while (hbuf.Length < 65536) {
                        int b = ns.ReadByte();
                        if (b < 0) return;
                        hbuf.WriteByte((byte)b);
                        if ((matched == 0 && b == '\r') ||
                            (matched == 1 && b == '\n') ||
                            (matched == 2 && b == '\r') ||
                            (matched == 3 && b == '\n')) {
                            matched++;
                            if (matched == 4) break;
                        } else {
                            matched = (b == '\r') ? 1 : 0;
                        }
                    }
                    string headerBlock = Encoding.ASCII.GetString(hbuf.ToArray());
                    string[] lines = headerBlock.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                    if (lines.Length == 0) return;
                    string[] reqParts = lines[0].Split(' ');
                    if (reqParts.Length < 2) return;
                    string method = reqParts[0].ToUpperInvariant();
                    string rawTarget = reqParts[1];
                    string path = rawTarget;
                    string query = "";
                    int qIdx = rawTarget.IndexOf('?');
                    if (qIdx >= 0) {
                        path = rawTarget.Substring(0, qIdx);
                        query = rawTarget.Substring(qIdx);
                    }

                    Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++) {
                        if (string.IsNullOrEmpty(lines[i])) break;
                        int col = lines[i].IndexOf(':');
                        if (col > 0) {
                            headers[lines[i].Substring(0, col).Trim()] = lines[i].Substring(col + 1).Trim();
                        }
                    }

                    int contentLen = 0;
                    if (headers.ContainsKey("Content-Length")) {
                        int.TryParse(headers["Content-Length"], NumberStyles.Integer, CultureInfo.InvariantCulture, out contentLen);
                    }
                    byte[] bodyBytes = new byte[contentLen];
                    int readTotal = 0;
                    while (readTotal < contentLen) {
                        int r = ns.Read(bodyBytes, readTotal, contentLen - readTotal);
                        if (r <= 0) break;
                        readTotal += r;
                    }

                    if (path == "/health") {
                        SendJson(ns, 200, "OK", new Dictionary<string, object> {
                            { "ok", true },
                            { "egoRunning", Process.GetProcessesByName("ego").Length > 0 },
                            { "pid", Process.GetCurrentProcess().Id },
                            { "sessionId", Process.GetCurrentProcess().SessionId }
                        });
                        return;
                    }

                    string hdrToken = headers.ContainsKey("X-Ego-Token") ? headers["X-Ego-Token"] : "";
                    if (hdrToken != Token) {
                        SendJson(ns, 401, "Unauthorized", new Dictionary<string, object> { { "error", "unauthorized" } });
                        return;
                    }

                    if (path == "/file" && method == "GET") {
                        Dictionary<string, string> qmap = ParseQuery(query);
                        string fpath = qmap.ContainsKey("path") ? qmap["path"] : "";
                        if (string.IsNullOrEmpty(fpath) || !File.Exists(fpath)) {
                            SendJson(ns, 404, "Not Found", new Dictionary<string, object> { { "error", "not_found" } });
                            return;
                        }
                        SendHttp(ns, 200, "OK", "application/octet-stream", File.ReadAllBytes(fpath));
                        return;
                    }

                    JavaScriptSerializer jss = new JavaScriptSerializer();
                    jss.MaxJsonLength = int.MaxValue;
                    Dictionary<string, object> payload = bodyBytes.Length > 0
                        ? jss.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bodyBytes))
                        : new Dictionary<string, object>();

                    if (path == "/file" && method == "POST") {
                        string fpath = Convert.ToString(payload["path"]);
                        byte[] data = Convert.FromBase64String(Convert.ToString(payload["contentB64"]));
                        string dir = Path.GetDirectoryName(fpath);
                        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                        File.WriteAllBytes(fpath, data);
                        SendJson(ns, 200, "OK", new Dictionary<string, object> { { "ok", true }, { "bytes", data.Length } });
                        return;
                    }

                    if (path == "/ps" && method == "POST") {
                        string script = Convert.ToString(payload["script"]);
                        int timeoutMs = payload.ContainsKey("timeoutMs") ? Convert.ToInt32(payload["timeoutMs"]) : 60000;
                        string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                        SendJson(ns, 200, "OK", RunSubprocess(
                            @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
                            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + enc,
                            null, timeoutMs));
                        return;
                    }

                    if (path == "/exec" && method == "POST") {
                        bool ensureBrowser = !payload.ContainsKey("ensureBrowser") || Convert.ToBoolean(payload["ensureBrowser"]);
                        if (ensureBrowser) EnsureEgoBrowser();

                        int timeoutMs = payload.ContainsKey("timeoutMs") ? Convert.ToInt32(payload["timeoutMs"]) : 300000;
                        byte[] stdinBytes = payload.ContainsKey("stdinB64") && payload["stdinB64"] != null && Convert.ToString(payload["stdinB64"]).Length > 0
                            ? Convert.FromBase64String(Convert.ToString(payload["stdinB64"]))
                            : new byte[0];

                        List<string> argList = new List<string>();
                        if (payload.ContainsKey("args") && payload["args"] is IEnumerable) {
                            foreach (object a in (IEnumerable)payload["args"]) {
                                argList.Add(Convert.ToString(a));
                            }
                        }

                        StringBuilder argBuilder = new StringBuilder();
                        for (int i = 0; i < argList.Count; i++) {
                            if (i > 0) argBuilder.Append(' ');
                            argBuilder.Append(QuoteArg(argList[i]));
                        }

                        string activeExe = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                            @".local\share\ego\active_version_dir\ego-browser.exe");
                        string exePath = File.Exists(activeExe)
                            ? activeExe
                            : @"C:\Program Files\Citro Labs\ego lite\Application\Current\ego-browser.exe";
                        SendJson(ns, 200, "OK", RunSubprocess(exePath, argBuilder.ToString(), stdinBytes, timeoutMs));
                        return;
                    }

                    SendJson(ns, 404, "Not Found", new Dictionary<string, object> { { "error", "not_found" } });
                } catch (Exception ex) {
                    Log("Client error: " + ex.ToString());
                    try { SendJson(ns, 500, "Internal Server Error", new Dictionary<string, object> { { "error", ex.Message } }); } catch {}
                }
            }
        }
    }

    static int Main(string[] args) {
        string home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ego-bridge");
        try { Directory.CreateDirectory(home); } catch {}
        LogPath = Path.Combine(home, "agentd.log");

        try {
            bool createdNew;
            Mutex mutex = new Mutex(true, @"Local\EgoAgentDaemon_19527", out createdNew);
            if (!createdNew) {
                Log("Already running, exiting duplicate instance.");
                return 0;
            }

            string tokenFile = @"C:\ProgramData\ego-bridge\token.txt";
            Token = File.ReadAllText(tokenFile, Encoding.UTF8).Trim();

            TcpListener listener = new TcpListener(IPAddress.Any, 19527);
            listener.Start();
            Log("TcpListener started on 0.0.0.0:19527 (pid=" + Process.GetCurrentProcess().Id + ", session=" + Process.GetCurrentProcess().SessionId + ")");

            ThreadPool.QueueUserWorkItem(_ => {
                try { EnsureEgoBrowser(); } catch (Exception ex) { Log("EnsureEgoBrowser err: " + ex.Message); }
            });

            while (true) {
                try {
                    TcpClient client = listener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(HandleClient, client);
                } catch (Exception ex) {
                    Log("Accept error: " + ex.Message);
                    Thread.Sleep(250);
                }
            }
        } catch (Exception fatal) {
            Log("FATAL: " + fatal.ToString());
            return 1;
        }
    }
}
