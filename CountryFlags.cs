using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OgConect
{
    internal static class CountryFlags
    {
        private static readonly Regex Emoji = new Regex(@"(?:\uD83C[\uDDE6-\uDDFF]){2}");
        private static readonly Regex Code = new Regex(@"(?<![A-Za-z0-9.])[A-Z]{2}(?![A-Za-z0-9.])");
        private static readonly Dictionary<string, ImageSource> Images = new Dictionary<string, ImageSource>();
        private static readonly ZipArchive Flags = new ZipArchive(
            typeof(CountryFlags).Assembly.GetManifestResourceStream("flags80.zip"), ZipArchiveMode.Read);

        // Called by the dashboard on the UI thread. Decode only countries in the list.
        internal static ImageSource Find(string name, out string country, out string title)
        {
            country = null;
            title = name;
            if (string.IsNullOrEmpty(name)) return null;
            foreach (var pattern in new[] { Emoji, Code })
            foreach (Match match in pattern.Matches(name))
            {
                string key = match.Value;
                if (pattern == Emoji)
                    key = new string(new[] { (char)('A' + key[1] - 0xDDE6), (char)('A' + key[3] - 0xDDE6) });
                ImageSource image;
                if (!Images.TryGetValue(key, out image))
                {
                    var entry = Flags.GetEntry((key == "UK" ? "gb" : key.ToLowerInvariant()) + ".png");
                    if (entry == null) continue;
                    // WPF defers decoding on non-seekable ZIP streams.
                    using (var stream = new MemoryStream())
                    {
                        using (var input = entry.Open()) input.CopyTo(stream);
                        stream.Position = 0;
                        var bitmap = new BitmapImage();
                        bitmap.BeginInit();
                        bitmap.CacheOption = BitmapCacheOption.OnLoad;
                        bitmap.StreamSource = stream;
                        bitmap.EndInit();
                        bitmap.Freeze();
                        image = Images[key] = bitmap;
                    }
                }
                country = key;
                title = name.Remove(match.Index, match.Length).Trim(' ', '|', '-', '•', '\uFE0F');
                if (title.Length == 0) title = key;
                return image;
            }
            return null;
        }
    }
}
