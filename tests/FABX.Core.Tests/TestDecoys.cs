using System.IO;
using Fabx.Core.Config;

namespace Fabx.Core.Tests
{
    /// <summary>Decoys and profiles for tests (also used by the service tests).</summary>
    public static class TestDecoys
    {
        public static DecoySpec Exodus => new()
        {
            Path = @"{AppData}\Exodus\exodus.wallet\seed.seco",
            Root = @"{AppData}\Exodus",
            RealAppMarkers = { @"{LocalAppData}\exodus" },
            Content = "binary",
            Label = "cartera Exodus",
        };

        public static DecoySpec Electrum => new()
        {
            Path = @"{AppData}\Electrum\wallets\default_wallet",
            Root = @"{AppData}\Electrum",
            Content = "text",
            Text = "{\"seed_version\": 18, \"keystore\": {\"xpub\": \"{rand}\"}}",
            Label = "cartera Electrum",
        };

        public static DecoySpec DesktopText => new()
        {
            Path = @"{Desktop}\contraseñas.txt",
            Hidden = true,
            Content = "text",
            Text = "correo: {rand}@ejemplo.com / clave: {rand}\r\n",
            Label = "contraseñas.txt del escritorio",
        };

        /// <summary><see cref="FabxConfig.SafeDefault"/> with these decoys.</summary>
        public static FabxConfig Config(params DecoySpec[] decoys)
        {
            var config = FabxConfig.SafeDefault();
            config.Decoys.AddRange(decoys);
            return config;
        }

        /// <summary>A fake profile like a real one: AppData\Roaming, AppData\Local and Desktop exist.</summary>
        public static UserProfile Profile(string name, params string[] files)
        {
            var profile = Profiles.NewProfile(name, files);
            foreach (var dir in new[] { @"AppData\Roaming", @"AppData\Local", "Desktop" })
                Directory.CreateDirectory(Path.Combine(profile.ProfileDir, dir));
            return profile;
        }
    }
}
