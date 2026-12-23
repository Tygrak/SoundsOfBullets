using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Godot;

namespace SoundOfBullets.Audio;

/// <summary>Everything the cover-art lookup knows about one track.</summary>
public sealed class SongIdentity
{
    public string SongPath = string.Empty;
    public string FileName = string.Empty;
    public string Title = string.Empty;
    public string Artist = string.Empty;
    public string Album = string.Empty;
    public string Game = string.Empty;
    public bool MaimaiJacket;

    /// <summary>Track length in seconds, used to choose the right same-name song.</summary>
    public double Duration;
}

/// <summary>
/// Resolves metadata for a track from its sidecar .lrc tags, ID3 tags, file name
/// and a small override table for tricky local files; scores online cover search
/// results; and manages the on-disk cover cache + optional sidecar artwork.
/// </summary>
public static class CoverArtLibrary
{
    private sealed record Override(string? Title = null, string? Artist = null,
        string? Album = null, string? Game = null);

    private static readonly Dictionary<string, Override> Overrides = new(StringComparer.OrdinalIgnoreCase)
    {
        ["omori ost - 086 worlds end valentine"] = new(
            Title: "World's End Valentine", Artist: "OMOCAT",
            Album: "Omori (Original Game Soundtrack), Pt. 2", Game: "OMORI"),
        ["scene - out of love"] = new(
            Title: "Out of Love", Artist: "SCENE",
            Game: "Z.A.T.O. // I Love the World and Everything In It"),
        ["what is your name_ - u & i"] = new(Title: "U & I", Artist: "what is your name?"),
        ["slime - gezebelle gaburgably"] = new(Title: "Slime", Artist: "Gezebelle Gaburgably"),
        ["puke (106_ true speed)"] = new(Title: "puke (106% true speed)", Artist: "smiling broadly"),
        ["willyrodriguezwastaken - stop calling"] = new(Title: "stop calling", Artist: "WillyRodriguezWasTaken"),
        ["kantina"] = new(Title: "Kantina", Artist: "Unwound"),
        ["porter robinson - goodbye to a world"] = new(Title: "Goodbye To a World", Artist: "Porter Robinson"),
        ["yeule - inferno"] = new(Title: "inferno", Artist: "yeule"),
        ["to see the other side"] = new(Title: "TO SEE THE OTHER SIDE", Artist: "nouns"),
    };

    public static string NormalizeKey(string value)
    {
        string lower = value.Trim().ToLowerInvariant();
        return Regex.Replace(lower, @"\s+", " ");
    }

    public static SongIdentity Resolve(string songPath)
    {
        string baseName = Path.GetFileNameWithoutExtension(songPath);
        string key = NormalizeKey(baseName);
        var identity = new SongIdentity
        {
            SongPath = songPath,
            FileName = baseName,
            Duration = GetAudioDuration(songPath),
        };

        (string tagTitle, string tagArtist, string tagAlbum) = ReadTags(songPath);
        (string lrcTitle, string lrcArtist, string lrcAlbum) = ReadLrcTags(songPath);

        tagTitle = CleanTitle(tagTitle);
        tagArtist = CleanArtist(tagArtist);
        tagAlbum = CleanTitle(tagAlbum);
        lrcTitle = CleanTitle(lrcTitle);
        lrcArtist = CleanArtist(lrcArtist);
        lrcAlbum = CleanTitle(lrcAlbum);

        string cleanBase = Regex.Replace(baseName.Replace('_', ' '), @"\s+", " ").Trim();
        (string fileLeft, string fileRight) = SplitFileName(cleanBase);

        // Clean sidecar tags are usually curated by a person and beat noisy
        // YouTube-derived ID3 tags.
        identity.Title = lrcTitle.Length > 0 ? lrcTitle : tagTitle;
        identity.Artist = lrcArtist.Length > 0 ? lrcArtist : tagArtist;
        identity.Album = lrcAlbum.Length > 0 ? lrcAlbum : tagAlbum;

        if (identity.Title.Length == 0)
        {
            identity.Title = fileRight.Length > 0 ? fileRight : cleanBase;
        }

        if (identity.Artist.Length == 0)
        {
            identity.Artist = fileLeft.Length > 0 ? fileLeft : string.Empty;
        }

        // Bracketed video titles such as "【maimai でらっくす】系ぎて / rintaro soma"
        // carry the game name and a slash-separated artist.
        if (key.Contains("maimai") && identity.FileName.Contains("\u7cfb\u304e\u3066"))
        {
            identity.Title = "\u7cfb\u304e\u3066";
            identity.Artist = "rintaro soma";
            identity.Game = "maimai \u3067\u3089\u3063\u304f\u3059";
            identity.MaimaiJacket = true;
        }

        if (Overrides.TryGetValue(key, out Override? ov))
        {
            if (ov.Title != null) identity.Title = ov.Title;
            if (ov.Artist != null) identity.Artist = ov.Artist;
            if (ov.Album != null) identity.Album = ov.Album;
            if (ov.Game != null)
            {
                identity.Game = ov.Game;
                identity.MaimaiJacket = identity.Game.Contains("maimai", StringComparison.OrdinalIgnoreCase);
            }
        }

        // Generic game-OST detection: "GAME OST - track", "GAME OST // track".
        if (identity.Game.Length == 0)
        {
            Match gameMatch = Regex.Match(identity.Title + " " + identity.Album + " " + cleanBase,
                @"^\s*(.+?)\s+OST\s*(?:[-/]|$)", RegexOptions.IgnoreCase);

            if (gameMatch.Success)
            {
                identity.Game = gameMatch.Groups[1].Value.Trim(' ', '-', '/', '.', ':');
            }
        }

        return identity;
    }

    /// <summary>Ordered search queries for album-cover services.</summary>
    public static List<string> BuildAlbumQueries(SongIdentity id)
    {
        var queries = new List<string>();

        void Add(string value)
        {
            value = Regex.Replace(value, @"\s+", " ").Trim();

            if (value.Length > 0 && !queries.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                queries.Add(value);
            }
        }

        if (id.Title.Length > 0 && id.Artist.Length > 0)
        {
            Add(id.Title + " " + id.Artist);
            Add(id.Artist + " " + id.Title);
            Add(CleanTitle(id.Title) + " " + id.Artist);
        }
        else if (id.Title.Length > 0)
        {
            Add(id.Title);
        }

        if (id.Album.Length > 0 && id.Artist.Length > 0)
        {
            Add(id.Album + " " + id.Artist);
        }

        if (id.Title.Length > 0 && id.Artist.Length > 0)
        {
            Add(id.Title + " " + id.Game);
        }

        return queries;
    }

    // -------------------------------------------------------------------------
    // Similarity / scoring used by the fetcher
    // -------------------------------------------------------------------------

    public static string NormalizeMatch(string value)
    {
        var sb = new StringBuilder(value.Length);

        foreach (char raw in value.ToLowerInvariant())
        {
            char c = raw switch
            {
                '\u2019' or '\u2018' => '\'',
                '&' => ' ',
                _ => raw,
            };

            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != ' ')
            {
                sb.Append(' ');
            }
        }

        return sb.ToString().Trim();
    }

    public static double Similarity(string a, string b)
    {
        a = NormalizeMatch(a);
        b = NormalizeMatch(b);

        if (a.Length == 0 || b.Length == 0)
        {
            return 0.0;
        }

        if (a == b)
        {
            return 1.0;
        }

        if (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))
        {
            double ratio = Math.Min(a.Length, b.Length) / (double)Math.Max(a.Length, b.Length);
            return 0.72 + 0.2 * ratio;
        }

        string[] aw = a.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] bw = b.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var aset = new HashSet<string>(aw, StringComparer.Ordinal);
        var bset = new HashSet<string>(bw, StringComparer.Ordinal);
        int common = aset.Count(bset.Contains);
        return common == 0 ? 0.0 : 2.0 * common / (aset.Count + bset.Count);
    }

    public static double DurationTolerance(double duration) =>
        Math.Clamp(duration * 0.02, 2.0, 5.0);

    public static double ScoreCandidate(string artist, string title, double candidateDuration,
        SongIdentity id)
    {
        if (title.Length == 0 || id.Title.Length == 0)
        {
            return 0.0;
        }

        double titleSim = Similarity(title, id.Title);
        double score = titleSim * 10.0;

        if (NormalizeMatch(title) == NormalizeMatch(id.Title))
        {
            score += 3.0;
        }

        if (id.Artist.Length > 0)
        {
            double artistSim = Similarity(artist, id.Artist);
            score += artistSim * 8.0;

            if (NormalizeMatch(artist) == NormalizeMatch(id.Artist))
            {
                score += 2.0;
            }
        }

        // Song length is the best way to separate same-name tracks (e.g. several
        // "Stop Calling" songs): prefer the closest duration and reject far ones.
        if (id.Duration > 1.0 && candidateDuration > 1.0)
        {
            double diff = Math.Abs(candidateDuration - id.Duration);
            if (diff <= 0.8)
            {
                score += 2.5;
            }
            else if (diff <= 2.0)
            {
                score += 1.0;
            }
            else
            {
                score -= diff * 0.35;
            }
        }
        else if (id.Duration > 1.0)
        {
            score -= 2.0;
        }

        string lowerTitle = title.ToLowerInvariant();
        string wanted = id.Title.ToLowerInvariant();

        foreach (string bad in new[] { "karaoke", "tribute", "8-bit", "lullaby", "music box",
                     "cover version", "instrumental version", "remix" })
        {
            if (lowerTitle.Contains(bad, StringComparison.Ordinal)
                && !wanted.Contains(bad, StringComparison.Ordinal))
            {
                score -= 6.0;
            }
        }

        return score;
    }

    public static bool IsAcceptableCandidate(double score, string artist, string title,
        double candidateDuration, SongIdentity id)
    {
        if (score < 8.0)
        {
            return false;
        }

        double titleSim = Similarity(title, id.Title);
        double artistSim = id.Artist.Length == 0 ? 1.0 : Similarity(artist, id.Artist);

        if (titleSim < 0.62 || artistSim < 0.45)
        {
            return false;
        }

        if (id.Duration > 1.0)
        {
            if (candidateDuration > 1.0
                && Math.Abs(candidateDuration - id.Duration) > DurationTolerance(id.Duration))
            {
                return false;
            }

            if (candidateDuration <= 1.0)
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsBadGameResultName(string name)
    {
        string lower = name.ToLowerInvariant();
        return lower.Contains("soundtrack") || lower.Contains(" art pack") || lower.EndsWith("art pack")
               || lower.Contains("digital art") || lower.Contains(" demo") || lower.EndsWith("demo")
               || lower.Contains("season pass") || lower.Contains("wallpaper") || lower.Contains("dlc");
    }

    private static double GetAudioDuration(string songPath)
    {
        try
        {
            AudioStream? stream = AudioStreamLoader.Load(songPath);
            double length = stream?.GetLength() ?? 0.0;
            return length > 0.5 ? length : 0.0;
        }
        catch (Exception)
        {
            return 0.0;
        }
    }

    // -------------------------------------------------------------------------
    // Tag readers
    // -------------------------------------------------------------------------

    private static (string Title, string Artist, string Album) ReadLrcTags(string songPath)
    {
        try
        {
            string lrcPath = ProjectSettings.GlobalizePath(LyricsLibrary.PathForSong(songPath));

            if (!File.Exists(lrcPath))
            {
                return (string.Empty, string.Empty, string.Empty);
            }

            string title = string.Empty;
            string artist = string.Empty;
            string album = string.Empty;

            foreach (string raw in File.ReadLines(lrcPath).Take(80))
            {
                string line = raw.Trim();

                if (line.Length < 5 || line[0] != '[')
                {
                    continue;
                }

                int close = line.IndexOf(']');

                if (close < 0) continue;

                string key = line[1..close].Trim().ToLowerInvariant();
                string value = line[(close + 1)..].Trim();

                if (key == "ti" && title.Length == 0) title = value;
                else if (key == "ar" && artist.Length == 0) artist = value;
                else if (key == "al" && album.Length == 0) album = value;
            }

            return (title, artist, album);
        }
        catch (Exception)
        {
            return (string.Empty, string.Empty, string.Empty);
        }
    }

    private static (string Title, string Artist, string Album) ReadTags(string songPath)
    {
        string global = ProjectSettings.GlobalizePath(songPath);

        string title = string.Empty;
        string artist = string.Empty;
        string album = string.Empty;

        try
        {
            if (!File.Exists(global))
            {
                return (title, artist, album);
            }

            using FileStream fs = File.OpenRead(global);
            byte[] header = new byte[10];

            if (fs.Read(header, 0, 10) == 10 && header[0] == 'I' && header[1] == 'D' && header[2] == '3')
            {
                int version = header[3];
                int flags = header[5];
                int size = ((header[6] & 0x7F) << 21) | ((header[7] & 0x7F) << 14)
                           | ((header[8] & 0x7F) << 7) | (header[9] & 0x7F);
                byte[] data = new byte[Math.Min(size, 4 * 1024 * 1024)];
                int read = 0;

                while (read < data.Length)
                {
                    int n = fs.Read(data, read, data.Length - read);

                    if (n <= 0) break;

                    read += n;
                }

                int pos = 0;

                if ((flags & 0x40) != 0)
                {
                    if (version == 4 && read >= 4)
                    {
                        int extSize = ((data[0] & 0x7F) << 21) | ((data[1] & 0x7F) << 14)
                                      | ((data[2] & 0x7F) << 7) | (data[3] & 0x7F);
                        pos = Math.Min(read, extSize);
                    }
                    else if (version == 3 && read >= 4)
                    {
                        int extSize = (data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3];
                        pos = Math.Min(read, extSize + 4);
                    }
                }

                while (pos + (version == 2 ? 6 : 10) <= read)
                {
                    string id;
                    int frameSize;

                    if (version == 2)
                    {
                        id = Encoding.ASCII.GetString(data, pos, 3);
                        frameSize = (data[pos + 3] << 16) | (data[pos + 4] << 8) | data[pos + 5];
                        pos += 6;
                    }
                    else
                    {
                        id = Encoding.ASCII.GetString(data, pos, 4);
                        int rawSize = (data[pos + 4] << 24) | (data[pos + 5] << 16)
                                      | (data[pos + 6] << 8) | data[pos + 7];

                        if (version == 4)
                        {
                            int syncSize = ((data[pos + 4] & 0x7F) << 21) | ((data[pos + 5] & 0x7F) << 14)
                                           | ((data[pos + 6] & 0x7F) << 7) | (data[pos + 7] & 0x7F);
                            frameSize = syncSize > 0 && syncSize <= read ? syncSize : rawSize;
                        }
                        else
                        {
                            frameSize = rawSize;
                        }

                        pos += 10;
                    }

                    if (id.Length == 0 || id[0] == '\0' || frameSize <= 0 || pos + frameSize > read)
                    {
                        break;
                    }

                    if (id == "TIT2" || id == "TT2")
                    {
                        title = DecodeTextFrame(data, pos, frameSize);
                    }
                    else if (id == "TPE1" || id == "TP1")
                    {
                        artist = DecodeTextFrame(data, pos, frameSize);
                    }
                    else if (id == "TALB" || id == "TAL")
                    {
                        album = DecodeTextFrame(data, pos, frameSize);
                    }

                    pos += frameSize;
                }
            }
            else if (fs.Length >= 128)
            {
                fs.Seek(-128, SeekOrigin.End);
                byte[] tag = new byte[128];

                if (fs.Read(tag, 0, 128) == 128 && tag[0] == 'T' && tag[1] == 'A' && tag[2] == 'G')
                {
                    title = Encoding.Latin1.GetString(tag, 3, 30).TrimEnd('\0', ' ');
                    artist = Encoding.Latin1.GetString(tag, 33, 30).TrimEnd('\0', ' ');
                    album = Encoding.Latin1.GetString(tag, 63, 30).TrimEnd('\0', ' ');
                }
            }
        }
        catch (Exception)
        {
            // Tags are an optional hint; a damaged MP3 must still reach the menu.
        }

        return (title, artist, album);
    }

    private static string DecodeTextFrame(byte[] data, int offset, int length)
    {
        if (length <= 1)
        {
            return string.Empty;
        }

        byte encoding = data[offset];
        int start = offset + 1;
        int count = length - 1;
        string text;

        try
        {
            text = encoding switch
            {
                1 => Encoding.Unicode.GetString(data, start, count),
                2 => Encoding.BigEndianUnicode.GetString(data, start, count),
                3 => Encoding.UTF8.GetString(data, start, count),
                _ => Encoding.Latin1.GetString(data, start, count),
            };
        }
        catch (Exception)
        {
            return string.Empty;
        }

        int nul = text.IndexOf('\0');

        if (nul >= 0)
        {
            text = text[..nul];
        }

        return text.Trim('\uFEFF', '\0', ' ');
    }

    private static string CleanArtist(string artist)
    {
        artist = artist.Trim();

        if (artist.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase))
        {
            artist = artist[..^8].Trim();
        }

        if (artist.EndsWith("VEVO", StringComparison.OrdinalIgnoreCase) && artist.Length > 4)
        {
            artist = artist[..^4].Trim();
        }

        return artist;
    }

    private static string CleanTitle(string title)
    {
        title = Regex.Replace(title,
            @"\s*[\(\[](official\s*(?:audio|video|music video|lyrics?)|lyric\s*video|audio)[\)\]]\s*$",
            string.Empty, RegexOptions.IgnoreCase);
        return title.Trim();
    }

    private static (string Left, string Right) SplitFileName(string name)
    {
        foreach (string sep in new[] { " - ", " \u2013 ", " \u2014 " })
        {
            int index = name.IndexOf(sep, StringComparison.Ordinal);

            if (index > 0)
            {
                return (name[..index].Trim(), name[(index + sep.Length)..].Trim());
            }
        }

        return (string.Empty, string.Empty);
    }
}

/// <summary>
/// Loads cover artwork from (in order) a same-name image sidecar next to the
/// song, or the persistent <c>user://covers</c> cache. Downloaded images are
/// resized and stored as PNG so subsequent runs work offline.
/// </summary>
public static class CoverArtCache
{
    private static readonly Dictionary<string, Texture2D> Memory = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] SidecarExtensions =
    {
        ".cover.png", ".cover.jpg", ".cover.jpeg", ".cover.webp",
        ".png", ".jpg", ".jpeg", ".webp",
    };

    public static string KeyFor(string songPath) =>
        CoverArtLibrary.NormalizeKey(Path.GetFileNameWithoutExtension(songPath));

    public static string CachePathFor(string songPath)
    {
        string key = KeyFor(songPath);
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(key));
        string hex = Convert.ToHexString(hash)[..16].ToLowerInvariant();
        return $"user://covers/{hex}.png";
    }

    public static string MetaPathFor(string songPath) =>
        Path.ChangeExtension(CachePathFor(songPath), ".txt");

    public static string? FindSidecar(string songPath)
    {
        try
        {
            int slash = songPath.LastIndexOf('/');
            string directory = slash >= 0 ? songPath[..slash] : songPath;
            string baseName = Path.GetFileNameWithoutExtension(songPath);
            string globalDir = ProjectSettings.GlobalizePath(directory);

            foreach (string ext in SidecarExtensions)
            {
                string candidate = Path.Combine(globalDir, baseName + ext);

                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        catch (Exception)
        {
            // Ignore unmapped/exotic paths.
        }

        return null;
    }

    public static Texture2D? TryGetCached(string songPath)
    {
        string key = KeyFor(songPath);

        string? sidecar = FindSidecar(songPath);

        if (sidecar != null)
        {
            Image? side = LoadImageFile(sidecar);

            if (side != null)
            {
                Texture2D tex = ImageTexture.CreateFromImage(side);
                Memory[key] = tex;
                return tex;
            }
        }

        if (Memory.TryGetValue(key, out Texture2D? memo))
        {
            return memo;
        }

        string cacheGlobal = ProjectSettings.GlobalizePath(CachePathFor(songPath));

        if (!File.Exists(cacheGlobal))
        {
            return null;
        }

        Image? image = LoadImageFile(cacheGlobal);

        if (image == null)
        {
            return null;
        }

        Texture2D texture = ImageTexture.CreateFromImage(image);
        Memory[key] = texture;
        return texture;
    }

    public static Texture2D? Store(byte[] body, string songPath, string source)
    {
        Image? image = DecodeImage(body);

        if (image == null)
        {
            return null;
        }

        try
        {
            int maxSide = Math.Max(image.GetWidth(), image.GetHeight());

            if (maxSide > 512)
            {
                double scale = 512.0 / maxSide;
                int w = Math.Max(1, (int)Math.Round(image.GetWidth() * scale));
                int h = Math.Max(1, (int)Math.Round(image.GetHeight() * scale));
                image.Resize(w, h, Image.Interpolation.Lanczos);
            }

            string cacheGlobal = ProjectSettings.GlobalizePath(CachePathFor(songPath));
            Directory.CreateDirectory(Path.GetDirectoryName(cacheGlobal)!);
            image.SavePng(cacheGlobal);

            try
            {
                string metaGlobal = ProjectSettings.GlobalizePath(MetaPathFor(songPath));
                File.WriteAllText(metaGlobal, source + "\n" + songPath + "\n");
            }
            catch (Exception)
            {
                // Metadata sidecar is only a debugging aid.
            }

            Texture2D texture = ImageTexture.CreateFromImage(image);
            Memory[KeyFor(songPath)] = texture;
            return texture;
        }
        catch (Exception ex)
        {
            GD.PrintErr($"CoverArt: cannot cache image for {songPath}: {ex.Message}");
            return null;
        }
    }

    public static Image? DecodeImage(byte[] body)
    {
        if (body.Length < 8)
        {
            return null;
        }

        if (body[0] == 0xFF && body[1] == 0xD8)
        {
            return TryDecode(body, 0);
        }

        if (body[0] == 0x89 && body[1] == 0x50 && body[2] == 0x4E && body[3] == 0x47)
        {
            return TryDecode(body, 1);
        }

        if (body.Length >= 12 && body[0] == 'R' && body[1] == 'I' && body[2] == 'F' && body[3] == 'F'
            && body[8] == 'W' && body[9] == 'E' && body[10] == 'B' && body[11] == 'P')
        {
            return TryDecode(body, 2);
        }

        return null;
    }

    private static Image? TryDecode(byte[] body, int format)
    {
        try
        {
            var image = new Image();
            Error error = format switch
            {
                0 => image.LoadJpgFromBuffer(body),
                1 => image.LoadPngFromBuffer(body),
                _ => image.LoadWebpFromBuffer(body),
            };
            return error == Error.Ok && !image.IsEmpty() ? image : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Image? LoadImageFile(string path)
    {
        try
        {
            return Image.LoadFromFile(path);
        }
        catch (Exception ex)
        {
            GD.PrintErr($"CoverArt: cannot load {path}: {ex.Message}");
            return null;
        }
    }
}
