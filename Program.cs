using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Drawing;

namespace VoiceShortcutApp
{
    static class Program
    {
        private static int port = 8000;
        private static HttpListener listener;
        private static bool isRunning = true;
        private static List<HttpListenerResponse> activeSseConnections = new List<HttpListenerResponse>();
        private static object lockObj = new object();
        private static NotifyIcon trayIcon;

        // キー状態をグローバルに取得するためのWin32 API
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int vKey);

        [STAThread]
        static void Main(string[] args)
        {
            // 利用可能なポートを自動取得
            port = GetFreePort();

            // HTTPサーバーの開始
            listener = new HttpListener();
            listener.Prefixes.Add(string.Format("http://localhost:{0}/", port));
            listener.Prefixes.Add(string.Format("http://127.0.0.1:{0}/", port));
            try
            {
                listener.Start();
                listener.BeginGetContext(OnRequest, null);
            }
            catch (Exception ex)
            {
                MessageBox.Show("HTTPサーバーの起動に失敗しました: " + ex.Message);
                return;
            }

            // キー入力を監視するバックグラウンドスレッドの開始
            Thread keyboardThread = new Thread(PollKeyboard);
            keyboardThread.IsBackground = true;
            keyboardThread.Start();

            // サイレント起動のチェック
            bool silent = false;
            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (arg.ToLower() == "/silent" || arg.ToLower() == "-silent")
                    {
                        silent = true;
                    }
                }
            }

            if (!silent)
            {
                // 既定のブラウザで音声認識画面を開く
                try
                {
                    System.Diagnostics.Process.Start(string.Format("http://localhost:{0}/", port));
                }
                catch (Exception)
                {
                    // ブラウザ起動失敗時は無視
                }
            }

            // タスクトレイアイコンの設定
            trayIcon = new NotifyIcon();
            trayIcon.Icon = SystemIcons.Application;
            trayIcon.Text = "音声認識アプリ (起動中)";
            trayIcon.Visible = true;

            // ダブルクリックで画面を開くイベントを追加
            trayIcon.DoubleClick += (sender, e) => {
                try
                {
                    System.Diagnostics.Process.Start(string.Format("http://localhost:{0}/", port));
                }
                catch {}
            };

            // 右クリックメニューの作成
            ContextMenu contextMenu = new ContextMenu();
            contextMenu.MenuItems.Add("終了", (sender, e) => {
                isRunning = false;
                trayIcon.Visible = false;
                try { listener.Stop(); } catch {}
                Application.Exit();
            });
            trayIcon.ContextMenu = contextMenu;

            // メッセージループの開始
            Application.Run();
        }

        // キー監視ループ
        static void PollKeyboard()
        {
            bool lastState = false;
            while (isRunning)
            {
                // F8キー (0x77) の状態を確認
                short keyState = GetAsyncKeyState(0x77);
                bool isDown = (keyState & 0x8000) != 0;

                if (isDown != lastState)
                {
                    lastState = isDown;
                    if (isDown)
                    {
                        SendSseEvent("start");
                    }
                    else
                    {
                        SendSseEvent("stop");
                    }
                }
                Thread.Sleep(20); // 20ms間隔で監視
            }
        }

        // HTTPリクエストハンドラ
        static void OnRequest(IAsyncResult ar)
        {
            try
            {
                HttpListenerContext context = listener.EndGetContext(ar);
                listener.BeginGetContext(OnRequest, null);

                HttpListenerRequest request = context.Request;
                HttpListenerResponse response = context.Response;

                // SSEイベント接続の処理
                if (request.Url.AbsolutePath == "/events")
                {
                    response.ContentType = "text/event-stream";
                    response.Headers.Add("Access-Control-Allow-Origin", "*");
                    response.Headers.Add("Cache-Control", "no-cache");
                    response.Headers.Add("Connection", "keep-alive");
                    
                    lock (lockObj)
                    {
                        activeSseConnections.Add(response);
                    }
                    return; // 接続を維持
                }

                // URLを新しいタブで開く処理
                if (request.Url.AbsolutePath == "/open")
                {
                    string urlToOpen = request.QueryString["url"];
                    if (!string.IsNullOrEmpty(urlToOpen))
                    {
                        try
                        {
                            System.Diagnostics.Process.Start(urlToOpen);
                        }
                        catch {}
                    }
                    response.StatusCode = 200;
                    response.OutputStream.Close();
                    return;
                }
                // 静的ファイル（PWA 用）の配信
                if (request.Url.AbsolutePath == "/manifest.json") {
                    string manifestPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "manifest.json");
                    if (File.Exists(manifestPath)) {
                        byte[] data = File.ReadAllBytes(manifestPath);
                        response.ContentType = "application/manifest+json";
                        response.ContentLength64 = data.Length;
                        response.OutputStream.Write(data, 0, data.Length);
                        response.OutputStream.Close();
                        return;
                    }
                }
                if (request.Url.AbsolutePath == "/sw.js") {
                    string swPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sw.js");
                    if (File.Exists(swPath)) {
                        byte[] data = File.ReadAllBytes(swPath);
                        response.ContentType = "application/javascript";
                        response.ContentLength64 = data.Length;
                        response.OutputStream.Write(data, 0, data.Length);
                        response.OutputStream.Close();
                        return;
                    }
                }
                if (request.Url.AbsolutePath == "/icon.svg") {
                    string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.svg");
                    if (File.Exists(iconPath)) {
                        byte[] data = File.ReadAllBytes(iconPath);
                        response.ContentType = "image/svg+xml";
                        response.ContentLength64 = data.Length;
                        response.OutputStream.Write(data, 0, data.Length);
                        response.OutputStream.Close();
                        return;
                    }
                }

                // 静的ファイル（PWA 用）の配信
                if (request.Url.AbsolutePath == "/manifest.json") {
                    string manifestPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "manifest.json");
                    if (File.Exists(manifestPath)) {
                        byte[] data = File.ReadAllBytes(manifestPath);
                        response.ContentType = "application/manifest+json";
                        response.ContentLength64 = data.Length;
                        response.OutputStream.Write(data, 0, data.Length);
                        response.OutputStream.Close();
                        return;
                    }
                }
                if (request.Url.AbsolutePath == "/sw.js") {
                    string swPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sw.js");
                    if (File.Exists(swPath)) {
                        byte[] data = File.ReadAllBytes(swPath);
                        response.ContentType = "application/javascript";
                        response.ContentLength64 = data.Length;
                        response.OutputStream.Write(data, 0, data.Length);
                        response.OutputStream.Close();
                        return;
                    }
                }
                if (request.Url.AbsolutePath == "/icon.svg") {
                    string iconPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icon.svg");
                    if (File.Exists(iconPath)) {
                        byte[] data = File.ReadAllBytes(iconPath);
                        response.ContentType = "image/svg+xml";
                        response.ContentLength64 = data.Length;
                        response.OutputStream.Write(data, 0, data.Length);
                        response.OutputStream.Close();
                        return;
                    }
                }
                // index.htmlの配信
                if (request.Url.AbsolutePath == "/" || request.Url.AbsolutePath == "/index.html")
                {
                    string htmlPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "index.html");
                    string content = "";
                    if (File.Exists(htmlPath))
                    {
                        content = File.ReadAllText(htmlPath, Encoding.UTF8);
                    }
                    else
                    {
                        content = "<html><body><h1>index.html not found!</h1></body></html>";
                    }

                    byte[] buffer = Encoding.UTF8.GetBytes(content);
                    response.ContentType = "text/html; charset=utf-8";
                    response.ContentLength64 = buffer.Length;
                    response.OutputStream.Write(buffer, 0, buffer.Length);
                    response.OutputStream.Close();
                    return;
                }

                response.StatusCode = 404;
                response.OutputStream.Close();
            }
            catch (Exception)
            {
                // エラー時は何もしない
            }
        }

        // SSEイベント送信
        static void SendSseEvent(string action)
        {
            string data = string.Format("data: {{\"action\": \"{0}\"}}\n\n", action);
            byte[] buffer = Encoding.UTF8.GetBytes(data);

            List<HttpListenerResponse> toRemove = new List<HttpListenerResponse>();

            lock (lockObj)
            {
                foreach (var response in activeSseConnections)
                {
                    try
                    {
                        response.OutputStream.Write(buffer, 0, buffer.Length);
                        response.OutputStream.Flush();
                    }
                    catch (Exception)
                    {
                        toRemove.Add(response);
                    }
                }

                foreach (var response in toRemove)
                {
                    try { response.OutputStream.Close(); } catch {}
                    activeSseConnections.Remove(response);
                }
            }
        }

        // 空きポートの探索
        static int GetFreePort()
        {
            System.Net.Sockets.TcpListener l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }
    }
}
