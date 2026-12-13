using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Fabx.Ui.Tests
{
    public class TextsTests
    {
        private static IEnumerable<PropertyInfo> TextProperties() =>
            typeof(Texts).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.PropertyType == typeof(string));

        [Theory]
        [InlineData("es")]
        [InlineData("en")]
        public void Every_text_exists_in_both_languages(string lang)
        {
            var texts = Texts.For(new CultureInfo(lang));
            var properties = TextProperties().ToList();
            Assert.NotEmpty(properties);
            foreach (var p in properties)
                Assert.False(string.IsNullOrWhiteSpace((string?)p.GetValue(texts)), $"{lang}: {p.Name} is empty");
            Assert.Equal(properties.Select(p => p.Name).OrderBy(n => n), Texts.KeysOf("es").OrderBy(n => n));
            Assert.Equal(properties.Select(p => p.Name).OrderBy(n => n), Texts.KeysOf("en").OrderBy(n => n));
        }

        [Theory]
        [InlineData("es", "He congelado un programa sospechoso")]
        [InlineData("es-MX", "He congelado un programa sospechoso")]
        [InlineData("en", "I froze a suspicious program")]
        [InlineData("en-US", "I froze a suspicious program")]
        [InlineData("fr-FR", "I froze a suspicious program")]
        [InlineData("", "I froze a suspicious program")]
        public void Spanish_for_es_and_English_otherwise(string culture, string title)
        {
            Assert.Equal(title, Texts.For(new CultureInfo(culture)).AlertTitle);
        }

        [Fact]
        public void Current_follows_the_current_UI_culture()
        {
            var old = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentUICulture = new CultureInfo("es-ES");
                Assert.Equal("FABX no está en marcha", Texts.Current.NotRunning);
                CultureInfo.CurrentUICulture = new CultureInfo("de-DE");
                Assert.Equal("FABX is not running", Texts.Current.NotRunning);
            }
            finally { CultureInfo.CurrentUICulture = old; }
        }

        [Fact]
        public void Fixed_texts_are_verbatim()
        {
            var es = Texts.For(new CultureInfo("es"));
            Assert.Equal("Cerrar y poner en cuarentena", es.CloseAndQuarantine);
            Assert.Equal("Es mío, dejarlo seguir", es.ItsMine);
            Assert.Equal("Ver detalles", es.ViewDetails);
            Assert.Equal("Permitir internet", es.AllowInternet);
            Assert.Equal("Mantener bloqueado", es.KeepBlocked);
            Assert.Equal("Cerrar programa", es.CloseProgram);
            Assert.Equal("Permitir siempre esta carpeta", es.AllowFolderAlways);
            Assert.Equal("Cerrarlo", es.CloseIt);
            Assert.Equal("Confío", es.Trust);
            Assert.Equal("Este programa sin firmar tiene permisos de administrador. Con ellos puede apagar cualquier protección, incluida esta. ¿Seguro que confías en él?", es.AdminWarning);
            Assert.Equal("Hack.exe es nuevo y no está firmado. Lo he dejado sin internet.", es.NetworkNotice("Hack.exe"));
        }
    }
}
