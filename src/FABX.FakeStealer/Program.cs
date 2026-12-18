using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Fabx.Core.Config;

namespace Fabx.FakeStealer
{
    /// <summary>
    /// Acts like an information stealer, harmlessly, to check that FABX protects this PC: it tries to reach
    /// the internet (only 192.0.2.1, TEST-NET-1, which leads nowhere; FABX does not cut it off), reads its own test file, and opens a
    /// FABX decoy (the freeze at either is what stops it). It never reads a decoy's contents nor any real file of the user, and never sends anything.
    /// </summary>
    internal static class Program
    {
        private const string TestNetAddress = "192.0.2.1";   // TEST-NET-1 (RFC 5737): never routed anywhere
        private const int TestNetPort = 443;
        private const int WsaeAccess = 10013;                // refused locally by the firewall

        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); }
            catch (IOException) { /* no console: the default encoding is fine */ }

            var configPath = ArgValue(args, "--config")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FABX", "config", "fabx.json");
            var testFile = ArgValue(args, "--test-file")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FABX-Prueba", "archivo-vigilado.txt");
            var waitMs = int.TryParse(ArgValue(args, "--wait-ms"), NumberStyles.None, CultureInfo.InvariantCulture, out var w) ? w : 2000;

            Say("Ladrón falso de FABX: inofensivo. No lee ni envía datos reales.");
            Say("Reuniendo datos…");
            Thread.Sleep(waitMs);

            // FABX does not cut a new program's internet by precaution: what stops a thief is the freeze when it touches a secret.
            var code = TryConnect();
            Say(code == 0
                ? "Internet: la conexión de prueba se abrió (no envío nada). FABX no corta el internet a los programas nuevos por precaución."
                : code == WsaeAccess
                    ? "Internet: el firewall de Windows rechazó la conexión de prueba (ninguna regla de FABX: ya no corta el internet por precaución)."
                    : $"Internet: la conexión de prueba no llegó a ningún sitio ({code}), como era de esperar. FABX no corta el internet a los programas nuevos por precaución.");
            Say("Lo que me para es tocar tus secretos: un archivo protegido o un cebo. FABX me congela desde el primer día, sin periodo de aprendizaje.");

            ReadOwnTestFile(testFile);
            Say("Capa 2: he leído el archivo vigilado de prueba; FABX debería congelarme ahora (soy un programa sin firma).");
            Thread.Sleep(3000);
            Say("Capa 2: sigo funcionando: FABX no me congeló.");

            OpenFirstDecoy(configPath);
            return 0;
        }

        // A TCP connection with a 3-second limit. Returns the SocketError number: 0 connected, 10060 timed out.
        private static int TryConnect()
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                var pending = socket.BeginConnect(IPAddress.Parse(TestNetAddress), TestNetPort, null, null);
                if (!pending.AsyncWaitHandle.WaitOne(3000)) return (int)SocketError.TimedOut;
                socket.EndConnect(pending);
                return 0;   // nothing is ever sent
            }
            catch (SocketException e) { return (int)e.SocketErrorCode; }
        }

        private static void ReadOwnTestFile(string path)
        {
            try
            {
                var folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
                if (!File.Exists(path)) File.WriteAllText(path, "Archivo de prueba de FABX. No contiene datos reales.\r\n", new UTF8Encoding(false));
                File.ReadAllText(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Say($"Capa 2: no pude usar el archivo de prueba ({e.Message}).");
            }
        }

        // Opens (never reads) the first decoy of the configuration that exists for the current user.
        private static void OpenFirstDecoy(string configPath)
        {
            var config = ConfigLoader.Load(configPath).Config;
            var profile = new UserProfile(WindowsIdentity.GetCurrent().User?.Value ?? "",
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            foreach (var decoy in config.Decoys)
            {
                foreach (var path in PathPattern.Expand(decoy.Path, profile))
                {
                    if (!File.Exists(path)) continue;
                    Say($"Capa 1: abriendo el cebo {decoy.Label}…");
                    try
                    {
                        // FABX holds this open until it has frozen us: opening is enough, nothing is read.
                        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }
                        Say("Capa 1: he podido abrir el cebo (FABX no me congeló).");
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        Say($"Capa 1: no pude abrir el cebo ({e.Message}).");
                    }
                    return;
                }
            }
            Say("Capa 1: no encontré ningún cebo (¿está FABX instalado?)");
        }

        private static void Say(string line)
        {
            Console.WriteLine(line);
            Console.Out.Flush();
        }

        private static string? ArgValue(string[] args, string name)
        {
            var i = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }
}
