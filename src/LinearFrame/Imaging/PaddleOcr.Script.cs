using System.Text;

namespace LinearFrame.Imaging;

/// <summary>
/// Which writing system is a line in? The quick reader takes letters it doesn't know for the likeliest ones it does - and
/// that gives them away: Cyrillic comes out as "a e n H T b 3", Arabic as "l i j J", Thai as "u n a v s", Korean as "0 | 4 号".
/// ScriptHints.txt says how often each letter turns up for each script, counted on 3 500 lines of public web pages and
/// made-up pages in twenty-odd languages; put together, a dozen letters are nearly always enough. So only the models
/// that are needed get loaded.
/// </summary>
internal static partial class PaddleOcr
{
    private static class Hints
    {
        /// <summary>The table's columns; the last three are for the general readers: Chinese and Japanese, Latin letters, no text at all (icons).</summary>
        public static readonly Reader?[] Columns = { Cyrillic, Greek, Arabic, Korean, Thai, Hindi, Tamil, Telugu, null, null, null };
        public const int Scripts = 8;

        private static readonly Dictionary<char, string> Table = Load();
        private static readonly string Unknown = Table[' '];

        private static Dictionary<char, string> Load()
        {
            // one letter per line, then a value per column: a = common ... z = never seen, 0.4 of a natural logarithm a step;
            // the first line (a space) is for letters that aren't listed
            var table = new Dictionary<char, string>();
            using var res = typeof(PaddleOcr).Assembly.GetManifestResourceStream("LinearFrame.ScriptHints.txt")!;
            using var text = new StreamReader(res, Encoding.UTF8);
            while (text.ReadLine() is { } line)
                if (line.Length == 1 + Columns.Length) table[line[0]] = line[1..];
            return table;
        }

        /// <summary>
        /// How well a reading fits each of the columns (logarithms: the differences count).
        /// <paramref name="numbers"/>: false leaves out the words without a single letter ("13 274 285" is the same in every script).
        /// </summary>
        public static double[] Fit(Reading r, bool numbers = true)
        {
            var fit = new double[Columns.Length];
            var glyphs = r.Glyphs;
            for (int i = 0; i < glyphs.Count; i++)
            {
                int to = i;
                bool letters = false;
                for (; to < glyphs.Count && !glyphs[to].IsSpace; to++) letters |= glyphs[to].Text.Length > 0 && char.IsLetter(glyphs[to].Text, 0);
                for (; i < to; i++)
                {
                    if (glyphs[i].Text.Length == 0 || !letters && !numbers) continue;
                    var row = Table.GetValueOrDefault(glyphs[i].Text[0], Unknown);
                    for (int k = 0; k < fit.Length; k++) fit[k] -= (row[k] - 'a') * 0.4;
                }
            }
            return fit;
        }
    }

    /// <summary>
    /// Says who is to read the lines the quick reader makes little of: the script's own reader where the page has that script,
    /// the bigger general one for the rest. (A small spot nobody can make anything of - an icon - is left alone.)
    /// </summary>
    private static void PlanStrange(List<Line> lines)
    {
        var strange = lines.Where(l => l.Quick!.Mean < KnownLine).ToList();
        int letters = lines.Sum(l => l.Quick!.Count), unknown = strange.Sum(l => l.Quick!.Count);
        // (between a lot of plain Latin text, blurred words and icons are likelier than another script)
        double doubt = letters > 2 * unknown ? 4 : 0;
        var evidence = new double[Hints.Scripts];
        var longest = new int[Hints.Scripts];
        var guess = new (int Script, double By)[strange.Count];
        for (int i = 0; i < strange.Count; i++)
        {
            var fit = Hints.Fit(strange[i].Quick!);
            int k = 0;
            for (int j = 1; j < Hints.Scripts; j++) if (fit[j] > fit[k]) k = j;
            double by = fit[k] - fit[Hints.Scripts..].Max() - doubt;
            guess[i] = (k, by);
            if (by <= 0 || strange[i].Crop.Ratio < 1) continue;
            evidence[k] += by;
            longest[k] = Math.Max(longest[k], strange[i].Quick!.Count);
        }
        // Among plain Latin text it takes a few words to believe in another script; when there is little else, a word will do
        // - its reader is asked then, but only believed when it is quite sure.
        const double Proof = 10;
        double need = Math.Max(doubt > 0 ? Proof : 2, evidence.Max() * 0.02);
        bool Present(int k) => evidence[k] >= need && longest[k] >= (doubt > 0 ? 3 : 2) && Hints.Columns[k]!.Installed;
        int main = Array.IndexOf(evidence, evidence.Max());
        var page = Present(main) ? Hints.Columns[main] : null;

        for (int i = 0; i < strange.Count; i++)
        {
            var l = strange[i];
            int k = guess[i].Script;
            l.Proven = evidence[k] >= Proof;
            if (guess[i].By >= (l.Proven ? 3 : 1) && Present(k))
            {
                l.Plan.Add(Hints.Columns[k]!);
                l.Score *= 0.7; // (how sure the quick reader is of letters it doesn't know says little)
            }
            if (page != null && !l.Plan.Contains(page)) l.Plan.Add(page);
            if (l.Crop.Ratio >= 1.8 || page != null || l.Quick!.Mean >= 0.4) l.Plan.Add(Careful);
        }

        // On a page that is mostly in that script, the quick reader is now and then rather sure of a line of it too: when it
        // is made of letters that look the same ("MOCKBA"), or just by chance. The letters tell here as well.
        if (page == null || unknown * 3 < letters) return;
        foreach (var l in lines)
        {
            if (l.Plan.Count > 0 || l.Quick!.Mean < KnownLine) continue;
            var fit = Hints.Fit(l.Quick, numbers: false);
            if (!OcrFix.CouldBe(l.Quick.Text, page.Script!) && (l.Quick.Lowest >= SureLetter || fit[main] <= fit[Hints.Scripts..].Max())) continue;
            l.Plan.Add(page);
            if (l.Quick.Lowest < SureLetter) l.Plan.Add(Careful);
            l.Score *= 0.7;
            l.Proven = evidence[main] >= Proof;
        }
    }
}
