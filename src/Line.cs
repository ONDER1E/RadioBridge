// The connection to the server, which comes back by itself, and signing in with the browser.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace RadioBridge
{
    public sealed class Line : IDisposable
    {
        const int HereMs = 15000;
        readonly Radio radio;
        readonly Uri address;
        readonly string key;
        readonly BlockingCollection<KeyValuePair<byte[], bool>> waiting = new BlockingCollection<KeyValuePair<byte[], bool>>(200);
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        public volatile string State = "Connecting...";
        public volatile bool Connected;
        public volatile bool KeyIsOld; // the server does not take it any more: sign in again

        // site: such as https://plan.example
        public Line(Radio radio, string site, string key)
        {
            this.radio = radio;
            this.key = key;
            address = new Uri(site.Replace("https://", "wss://").Replace("http://", "ws://") + "/voice/radio");
            radio.Send = (data, text) => { if (Connected) waiting.TryAdd(new KeyValuePair<byte[], bool>(data, text)); };
            new Thread(Run) { IsBackground = true, Name = "line" }.Start();
        }

        void Run()
        {
            int pause = 1000;
            while (!stop.IsCancellationRequested)
            {
                using (var socket = new ClientWebSocket())
                {
                    try
                    {
                        socket.Options.SetRequestHeader("Authorization", "Bearer " + key);
                        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                        if (!socket.ConnectAsync(address, stop.Token).Wait(15000)) throw new TimeoutException();
                        radio.Begin();
                        KeyValuePair<byte[], bool> old;
                        while (waiting.TryTake(out old)) { } // from before
                        Connected = true;
                        State = "Connected";
                        pause = 1000;
                        using (var over = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                        {
                            var sender = new Thread(() => Sender(socket, over)) { IsBackground = true, Name = "sender", Priority = ThreadPriority.AboveNormal };
                            sender.Start();
                            Receive(socket, over.Token);
                            over.Cancel();
                            sender.Join(1000);
                        }
                    }
                    catch (Exception error)
                    {
                        if (error.ToString().Contains("401")) KeyIsOld = true;
                    }
                }
                Connected = false;
                if (KeyIsOld || radio.End != "") { State = KeyIsOld ? "Sign in again." : radio.EndWords; return; }
                if (stop.IsCancellationRequested) return;
                State = "No connection. Trying again...";
                stop.Token.WaitHandle.WaitOne(pause);
                pause = Math.Min(pause * 2, 20000);
            }
        }

        void Sender(WebSocket socket, CancellationTokenSource over)
        {
            try
            {
                int here = Environment.TickCount;
                while (!over.IsCancellationRequested)
                {
                    KeyValuePair<byte[], bool> next;
                    if (waiting.TryTake(out next, 500, over.Token)) socket.SendAsync(new ArraySegment<byte>(next.Key), next.Value ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, over.Token).Wait(over.Token);
                    if (unchecked(Environment.TickCount - here) < HereMs) continue;
                    here = Environment.TickCount;
                    radio.Here();
                }
            }
            catch (Exception) { over.Cancel(); } // Receive ends too, and Run begins anew
        }

        void Receive(WebSocket socket, CancellationToken over)
        {
            var room = new byte[8192];
            int at = 0;
            while (!over.IsCancellationRequested)
            {
                var asked = socket.ReceiveAsync(new ArraySegment<byte>(room, at, room.Length - at), over);
                asked.Wait(over);
                var got = asked.Result;
                if (got.MessageType == WebSocketMessageType.Close) return;
                at += got.Count;
                if (!got.EndOfMessage) { if (at == room.Length) return; continue; }
                var data = new byte[at];
                Buffer.BlockCopy(room, 0, data, 0, at);
                at = 0;
                if (got.MessageType == WebSocketMessageType.Text) radio.HearText(Encoding.UTF8.GetString(data));
                else radio.HearSound(data);
            }
        }

        public void Dispose() { stop.Cancel(); }
    }

    // Signing in: the browser opens the website, and comes back to an address on this computer with a code that only this program can use.
    public sealed class SignIn : IDisposable
    {
        public string Key, Name, Problem; // Key and Name once it is done
        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        readonly string site, state = Letters(24), verifier = Letters(32);
        volatile bool over;
        volatile string pasted; // the address that the browser could not open
        public string Address; // for the browser

        public SignIn(string site) { this.site = site; }

        static string Base64(byte[] data) { return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }
        static string Letters(int bytes)
        {
            var data = new byte[bytes];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(data);
            return Base64(data);
        }

        // Begins to wait, and gives the address for the browser.
        public string Begin()
        {
            listener.Start();
            string challenge;
            using (var sha = SHA256.Create()) challenge = Base64(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            return Address = site + "/voice/link?port=" + ((IPEndPoint)listener.LocalEndpoint).Port + "&state=" + state + "&challenge=" + challenge;
        }

        // Waits for the browser. Call it on a thread of its own. Returns whether there is a key.
        public bool Wait(int seconds)
        {
            var clock = Stopwatch.StartNew();
            while (!over && clock.Elapsed.TotalSeconds < seconds)
            {
                if (pasted != null)
                {
                    int at = pasted.IndexOf("/?");
                    var brought = at < 0 ? null : Code("GET " + pasted.Substring(at).Trim() + " HTTP/1.1");
                    pasted = null;
                    if (brought != null) return Change(brought);
                    Problem = "That is not the address from the browser. It begins with http://127.0.0.1";
                }
                if (!listener.Pending()) { Thread.Sleep(50); continue; }
                try
                {
                    using (var client = listener.AcceptTcpClient())
                    {
                        client.ReceiveTimeout = client.SendTimeout = 3000;
                        var stream = client.GetStream();
                        var line = new StreamReader(stream, Encoding.ASCII).ReadLine() ?? "";
                        var code = Code(line);
                        bool fine = code != null && Change(code);
                        var page = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>RadioBridge</title><body style=\"font:18px system-ui;background:#101215;color:#e8ecf0;padding:3em\"><h1>" + (fine ? "You are signed in" : "That did not work") + "</h1><p>" + (fine ? "You can close this page and go back to RadioBridge." : "Go back to RadioBridge and press \"Sign in\" again."));
                        var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (code == null ? "404 Not Found" : "200 OK") + "\r\ncontent-type: text/html; charset=utf-8\r\ncontent-length: " + page.Length + "\r\nreferrer-policy: no-referrer\r\nconnection: close\r\n\r\n");
                        stream.Write(head, 0, head.Length);
                        stream.Write(page, 0, page.Length);
                        if (code != null) return fine;
                    }
                }
                catch (IOException) { }
                catch (SocketException) { }
            }
            Problem = over ? "" : "Nobody came back from the browser. Try again.";
            return false;
        }

        // If the browser cannot come back here by itself, the player copies its address into the window.
        public void Paste(string address) { Problem = null; pasted = address; }

        // The code in "GET /?code=...&state=... HTTP/1.1", or nil if it is not for us.
        public string Code(string line)
        {
            var parts = line.Split(' ');
            if (parts.Length < 2 || parts[0] != "GET" || !parts[1].StartsWith("/?")) return null;
            string code = null, back = null;
            foreach (var pair in parts[1].Substring(2).Split('&'))
            {
                int at = pair.IndexOf('=');
                if (at < 0) continue;
                if (pair.Substring(0, at) == "code") code = Uri.UnescapeDataString(pair.Substring(at + 1));
                if (pair.Substring(0, at) == "state") back = Uri.UnescapeDataString(pair.Substring(at + 1));
            }
            return back == state && !string.IsNullOrEmpty(code) ? code : null;
        }

        bool Change(string code)
        {
            try
            {
                var ask = (HttpWebRequest)WebRequest.Create(site + "/voice/key");
                ask.Method = "POST";
                ask.ContentType = "application/x-www-form-urlencoded";
                ask.UserAgent = "RadioBridge";
                ask.Timeout = 15000;
                var body = Encoding.ASCII.GetBytes("code=" + Uri.EscapeDataString(code) + "&verifier=" + verifier);
                using (var stream = ask.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (var reply = ask.GetResponse())
                using (var reader = new StreamReader(reply.GetResponseStream(), Encoding.UTF8))
                {
                    var said = new JavaScriptSerializer().DeserializeObject(reader.ReadToEnd()) as Dictionary<string, object>;
                    Key = said == null || !said.ContainsKey("key") ? null : said["key"] as string;
                    Name = said == null || !said.ContainsKey("name") ? "" : said["name"] as string;
                    return !string.IsNullOrEmpty(Key);
                }
            }
            catch (WebException) { Problem = "The website did not take it. Try again."; }
            catch (ArgumentException) { Problem = "The website said something strange. Try again."; }
            return false;
        }

        public void Dispose() { over = true; listener.Stop(); }
    }
}
