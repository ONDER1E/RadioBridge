// Where the program begins. The libraries are inside the exe, so that there is one file to start.
using System;
using System.IO;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace RadioBridge
{
    static class Start
    {
        public static byte[] Inside(string name)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            {
                if (stream == null) return null;
                var data = new byte[stream.Length];
                int at = 0, got;
                while (at < data.Length && (got = stream.Read(data, at, data.Length - at)) > 0) at += got;
                return data;
            }
        }

        // The website that this copy belongs to, as build.ps1 has put it in, or "".
        public static string Site { get { var data = Inside("site"); return data == null ? "" : Encoding.UTF8.GetString(data).Trim(); } }

        [STAThread]
        static int Main(string[] words)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) =>
            {
                var data = Inside(new AssemblyName(e.Name).Name + ".dll");
                return data == null ? null : Assembly.Load(data);
            };
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; // and 1.3
            return Go(words);
        }

        // Not in Main: what is in here needs the libraries, and Windows looks for them as soon as it reads a function.
        [MethodImpl(MethodImplOptions.NoInlining)]
        static int Go(string[] words)
        {
#if TEST
            return Test.Run(words);
#else
            if (words.Length >= 2 && words[0] == "-look") { System.Windows.Forms.Application.EnableVisualStyles(); Window.Picture(words[1], words.Length > 2); return 0; }
            bool first;
            using (new Mutex(true, "RadioBridge", out first))
            {
                if (!first) return 0; // it is open already
                System.Windows.Forms.Application.EnableVisualStyles();
                System.Windows.Forms.Application.Run(new Window(false));
            }
            return 0;
#endif
        }
    }
}
