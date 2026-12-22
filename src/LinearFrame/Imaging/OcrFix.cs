using System.Globalization;
using System.Text;
using Glyph = LinearFrame.Imaging.PaddleOcr.Glyph;

namespace LinearFrame.Imaging;

/// <summary>
/// Small slips of the recognisers, put right. They never invent anything: a letter only ever changes into a look-alike -
/// mostly the model's own second choice - and only when its surroundings speak for it:
/// * icons taken for a Chinese character on a page without any Chinese;
/// * letters of two alphabets in one word (a Greek Ο in "FOTO");
/// * a letter among digits or a digit among letters (2O26, l00, APls, l/O);
/// * a mark the page's language doesn't have (Ċeska on a Czech page);
/// * a word the Windows dictionary doesn't know that becomes one with the second choice ("Lódź" → "Łódź"; only on pages in
///   Polish and, where there is a dictionary for it, English).
/// </summary>
internal static class OcrFix
{
    // the letters that look the same in Latin, Cyrillic and Greek print
    private const string LatinLikeCyrillic = "ABCEHIJKMOPSTXYaceijopsxy", CyrillicLikeLatin = "АВСЕНІЈКМОРЅТХУасеіјорѕху";
    private const string LatinLikeGreek = "ABEZHIKMNOPTYXov", GreekLikeLatin = "ΑΒΕΖΗΙΚΜΝΟΡΤΥΧον";

    /// <summary>Chinese characters that are little more than a box - what icons and check boxes get taken for.</summary>
    private const string Boxes = "口日曰田目回囗国固由甲申中图圖凸凹四西品吕亩";

    private const string FullWidth = "，：（）！？；。、【】～％＋－／＝＂＇", HalfWidth = ",:()!?;.,[]~%+-/=\"'";

    // ------------------------------------------------------------------ what a page is written with

    /// <summary>
    /// The letters with marks of the languages written in Latin letters - to tell a slip (Ċ on a Czech page) from a letter
    /// that belongs there.
    /// </summary>
    private static readonly string[] Alphabets =
    {
        "ąćęłńóśźż", "áäčďéěíĺľňóôŕřšťúůýž", "äöüß", "àâæçéèêëîïôœùûüÿ", "áéíñóúü", "àáâãçéêíóôõú", "àèéìíîòóùú", // Polish; Czech, Slovak; German; French; Spanish; Portuguese; Italian
        "áéíóöőúüű", "ăâîșțşţ", "čćđšž", "åäöæøé", "çğıiöşüâîû", // Hungarian; Romanian; Croatian, Slovenian; Swedish, Danish, Norwegian, Finnish; Turkish
        "ąčęėįšųūž", "āčēģīķļņšūž", "äõöüšž", "áæðéíóöþúý", // Lithuanian; Latvian; Estonian; Icelandic
    };

    private sealed class Page
    {
        /// <summary>The alphabets that go best with the letters the readers were sure of.</summary>
        private readonly string[] _alphabets;
        public readonly bool Chinese;
        /// <summary>Polish - or, as far as can be seen, English: the dictionaries can help.</summary>
        public readonly bool Polish, Plain;

        public Page(List<List<Glyph>> lines)
        {
            int real = 0, sure = 0, letters = 0;
            var marked = new List<char>();
            var maybe = new List<char>();
            foreach (var line in lines)
                for (int i = 0; i < line.Count; i++)
                {
                    var g = line[i];
                    if (g.Text.Length == 0 || g.IsSpace) continue;
                    char c = g.Text[0];
                    letters++;
                    if (g.P >= 0.9f && IsLatin(c) && c >= '\u0080') marked.Add(char.ToLowerInvariant(c));
                    else if (g.P < 0.8f && g.P2 >= 0.15f && IsLatin(c) && g.Second.Length == 1 && g.Second[0] >= '\u0080' && Base(g.Second[0]) == c) maybe.Add(char.ToLowerInvariant(g.Second[0]));
                    // a real one has company
                    if (g.P < 0.8f || !IsChinese(c)
                        || !(i > 0 && line[i - 1].Text.Length > 0 && IsChinese(line[i - 1].Text[0]) || i + 1 < line.Count && line[i + 1].Text.Length > 0 && IsChinese(line[i + 1].Text[0]))) continue;
                    if (!Boxes.Contains(c)) real++;
                    if (g.P >= 0.95f) sure++;
                }
            // (a word on its own - "目次" - has just the one)
            Chinese = real >= 2 || real == 1 && sure >= 2 && sure * 2 >= letters;
            // no mark anywhere, but the reader wondered about some ("Szczegoly": an ó? an ł?): that tells the language as well
            if (marked.Count == 0) marked = maybe;
            var fits = Alphabets.Select(a => marked.Count(a.Contains)).ToArray();
            int best = fits.Max();
            // (at least two such letters, and four of five in the alphabet: otherwise there is no telling)
            _alphabets = best < 2 || best < marked.Count * 0.8 ? Array.Empty<string>() : Alphabets.Where((_, i) => fits[i] == best).ToArray();
            Polish = best >= 1 && fits[0] == best && best >= marked.Count * 0.8;
            Plain = marked.Count == 0;
        }

        /// <summary>A letter that isn't in the page's language, where the other one is.</summary>
        public bool Foreign(char c, char other)
        {
            if (_alphabets.Length == 0 || c < '\u0080') return false;
            c = char.ToLowerInvariant(c);
            other = char.ToLowerInvariant(other);
            return !_alphabets.Any(a => a.Contains(c)) && (other < '\u0080' || _alphabets.Any(a => a.Contains(other)));
        }
    }

    /// <summary>Chinese characters and the Japanese syllables.</summary>
    private static bool IsChinese(char c) => c is >= '\u2e80' and <= '\u2fdf' or >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff'
                                             || char.IsSurrogate(c);

    private static bool IsLatin(char c) => char.IsLetter(c) && c < '\u0250' || c is >= '\u1e00' and <= '\u1eff';
    private static bool IsCyrillic(char c) => c is >= '\u0400' and <= '\u052f';
    private static bool IsGreek(char c) => c is >= '\u0370' and <= '\u03ff' or >= '\u1f00' and <= '\u1fff';

    /// <summary>Could a text read as Latin letters be this script instead ("MOCKBA", "TOP")? Only look-alikes, and at least one.</summary>
    public static bool CouldBe(string text, PaddleOcr.Script script)
    {
        string alike = script.Has('А') ? LatinLikeCyrillic : script.Has('Α') ? LatinLikeGreek : "";
        bool any = false;
        foreach (char c in text)
        {
            if (!char.IsLetter(c)) continue;
            if (!alike.Contains(c)) return false;
            any = true;
        }
        return any;
    }

    // ------------------------------------------------------------------ line by line

    public static List<List<Glyph>> Mend(List<List<Glyph>> lines)
    {
        var page = new Page(lines);
        var doubts = new List<Doubt>();
        var mended = lines.Select(l => MendLine(l, page, doubts)).ToList();
        KnownWords(doubts, page);
        return mended;
    }

    private static List<Glyph> MendLine(List<Glyph> read, Page page, List<Doubt> doubts)
    {
        var line = new List<Glyph>(read);
        bool chinese = line.Any(g => g.Text.Length > 0 && IsChinese(g.Text[0]) && !Boxes.Contains(g.Text[0]));
        if (!page.Chinese)
        {
            line.RemoveAll(g => g.Text.Length > 0 && IsChinese(g.Text[0]));
            chinese = false;
        }
        for (int i = 0; i < line.Count && !chinese; i++)
            if (line[i].Text.Length == 1 && FullWidth.IndexOf(line[i].Text[0]) is >= 0 and var at) line[i] = line[i] with { Text = HalfWidth[at].ToString() };
        // (what an icon left behind: a space at the start or end, two in a row)
        for (int i = line.Count - 1; i >= 0; i--)
            if (line[i].IsSpace && (i == 0 || i == line.Count - 1 || line[i - 1].IsSpace)) line.RemoveAt(i);

        int start = 0;
        for (int i = 0; i <= line.Count; i++)
        {
            if (i < line.Count && !line[i].IsSpace) continue;
            if (i > start) MendWord(line, start, i, page, doubts);
            start = i + 1;
        }
        return line;
    }

    private static char At(List<Glyph> line, int i) => line[i].Text.Length > 0 ? line[i].Text[0] : '\0';
    private static void Put(List<Glyph> line, int i, char c) => line[i] = line[i] with { Text = c.ToString() };

    private static void MendWord(List<Glyph> line, int from, int to, Page page, List<Doubt> doubts)
    {
        // „ is in neither reader's list: it comes out as commas in front of the word
        if (to - from > 2 && At(line, from) == ',' && At(line, from + 1) == ',' && char.IsLetterOrDigit(At(line, from + 2))) { Put(line, from, '„'); line[from + 1] = line[from + 1] with { Text = "" }; }
        else if (to - from > 1 && At(line, from) == ',' && char.IsLetter(At(line, from + 1)) && line.Skip(from + 1).Any(g => g.Text is "\"" or "”" or "“")) Put(line, from, '„');
        // "edit | view": a stroke between words is a stroke, not an I the reader isn't sure of
        else if (to - from == 1 && At(line, from) is 'I' or 'l' && line[from].P < 0.93f && line[from].Second == "|" && line[from].P2 >= 0.1f && from > 0 && to < line.Count) Put(line, from, '|');
        OneAlphabet(line, from, to);
        MarksOfThePage(line, from, to, page);
        OddOneOut(line, from, to);
        // each run of letters on its own ("gęślą-jaźń", "(Łódź)")
        int start = from;
        for (int i = from; i <= to; i++)
        {
            if (i < to && line[i].Text.Length == 1 && IsLatin(At(line, i))) continue;
            if (i - start >= 2 && (page.Polish || page.Plain)) Doubtful(line, start, i, page, doubts);
            start = i + 1;
        }
    }

    /// <summary>A word is in one alphabet: look-alikes of the few are changed into letters of the many - if that makes it whole.</summary>
    private static void OneAlphabet(List<Glyph> line, int from, int to)
    {
        int latin = 0, cyrillic = 0, greek = 0;
        for (int i = from; i < to; i++)
        {
            char c = At(line, i);
            if (IsLatin(c)) latin++;
            else if (IsCyrillic(c)) cyrillic++;
            else if (IsGreek(c)) greek++;
        }
        if ((latin > 0 ? 1 : 0) + (cyrillic > 0 ? 1 : 0) + (greek > 0 ? 1 : 0) != 2) return;
        var (few, many) = latin == 0 ? (GreekLikeLatin, CyrillicLikeLatin)
            : cyrillic > 0 ? (LatinLikeCyrillic, CyrillicLikeLatin) : (LatinLikeGreek, GreekLikeLatin);
        if (latin == 0) return; // Greek with Cyrillic: nobody's word
        // which way round leaves no foreign letter? The larger part decides when both do.
        bool toOther = true, toLatin = true;
        for (int i = from; i < to; i++)
        {
            char c = At(line, i);
            if (IsLatin(c) && !few.Contains(c)) toOther = false;
            if ((IsCyrillic(c) || IsGreek(c)) && !many.Contains(c)) toLatin = false;
        }
        if (!toOther && !toLatin) return;
        bool latinWins = toLatin && (!toOther || latin >= cyrillic + greek);
        string a = latinWins ? many : few, b = latinWins ? few : many;
        for (int i = from; i < to; i++)
            if (a.IndexOf(At(line, i)) is >= 0 and var at) Put(line, i, b[at]);
    }

    /// <summary>A doubtful letter with a mark the page's language doesn't have, whose second choice - the same letter with another mark, or none - it does.</summary>
    private static void MarksOfThePage(List<Glyph> line, int from, int to, Page page)
    {
        for (int i = from; i < to; i++)
        {
            var g = line[i];
            if (g.P >= 0.9f || g.P2 < 0.05f || g.Text.Length != 1 || g.Second.Length != 1) continue;
            char a = g.Text[0], b = g.Second[0];
            if (a >= '\u0080' && Base(a) == Base(b) && page.Foreign(a, b)) Put(line, i, b);
        }
    }

    private enum Kind { None, Digit, Upper, Lower }

    private static Kind KindOf(char c) => char.IsDigit(c) ? Kind.Digit : char.IsUpper(c) ? Kind.Upper : char.IsLower(c) ? Kind.Lower : Kind.None;

    /// <summary>A digit among letters, a letter among digits, a small l among capitals.</summary>
    private static void OddOneOut(List<Glyph> line, int from, int to)
    {
        int digits = 0, upper = 0, lower = 0, ell = 0, oh = 0;
        for (int i = from; i < to; i++)
        {
            char c = At(line, i);
            switch (KindOf(c))
            {
                case Kind.Digit: digits++; break;
                case Kind.Upper: upper++; if (c == 'O') oh++; else if (c == 'I') ell++; break;
                case Kind.Lower: lower++; if (c == 'o') oh++; else if (c == 'l') ell++; break;
            }
        }
        int letters = upper + lower;
        for (int i = from; i < to; i++)
        {
            char c = At(line, i);
            // 2O26, 1O:30, 12:oo - nothing but digits and round letters
            if (c is 'O' or 'o' && digits > 0 && letters == oh + ell && digits + oh + ell >= 2)
            {
                // (a last "o" may be a degree sign: only when the model thought of a zero itself)
                if (i == to - 1 && c == 'o' && !line[i].Second.StartsWith('0')) continue;
                Put(line, i, '0');
            }
            else if (c is 'l' or 'I' && digits >= 2 && letters == oh + ell) Put(line, i, '1');
            // APls, l/O, USB-lD: a small l where everything else is a capital (but not "Ul.", "l'ONU")
            else if (c == 'l' && upper > 0 && digits == 0 && OnlyCapitalsElse(line, from, to)
                     && (i == from ? to - from > 1 && At(line, i + 1) is not ('\'' or '’') : upper >= 2)) Put(line, i, 'I');
            // VItava, AIbert: a capital I inside a word that goes on in small letters is a small l (after its first letter
            // even when the model is sure of it - but not in "XIème", "AIs")
            else if (c == 'I' && i > from && i < to - 1 && char.IsLower(At(line, i + 1)) && line[i].Second == "l"
                     && (line[i].P2 >= 0.03f || i == from + 1 && char.IsUpper(At(line, from)) && to - i > 4 && Enumerable.Range(i + 1, 4).All(j => char.IsLower(At(line, j))))) Put(line, i, 'l');
            // 50°5'15*: the small sign after the seconds
            else if (c == '*' && i > from + 2 && char.IsDigit(At(line, i - 1)) && Enumerable.Range(from, i - from).Any(j => At(line, j) == '°')) Put(line, i, '"');
            // he1p, C0NTACT, wiIl: the model's second choice fits its neighbours on both sides, the first one neither
            else if (i > from && i < to - 1 && line[i].P2 >= 0.03f && line[i].Second.Length == 1)
            {
                Kind before = KindOf(At(line, i - 1)), here = KindOf(c), after = KindOf(At(line, i + 1)), second = KindOf(line[i].Second[0]);
                if (before == after && before != Kind.None && here != before && second == before && here != Kind.None && LooksLike(c, line[i].Second[0])) Put(line, i, line[i].Second[0]);
            }
        }
    }

    private static bool OnlyCapitalsElse(List<Glyph> line, int from, int to)
    {
        int upper = 0;
        for (int i = from; i < to; i++)
        {
            char c = At(line, i);
            if (char.IsUpper(c)) upper++;
            else if (char.IsLower(c) && c != 'l' && !(c == 's' && i == to - 1 && upper >= 2)) return false;
        }
        return true;
    }

    private static readonly string[] Alike = { "0OoQD", "1lI|i!", "5Ss", "8B", "2Zz", "6b", "9gq", "Cc", "Vv", "Ww", "Xx", "Pp", "Kk", "Uu" };
    private static bool LooksLike(char a, char b) => Alike.Any(s => s.Contains(a) && s.Contains(b));

    /// <summary>A word (letters only) with an uncertain letter, and what else it could be, likeliest first.</summary>
    private sealed record Doubt(List<Glyph> Line, string Word, List<(string Word, int[] At)> Others);

    /// <summary>The model's second choices for a word's least certain letters, one or two at a time.</summary>
    private static void Doubtful(List<Glyph> line, int from, int to, Page page, List<Doubt> doubts)
    {
        int n = to - from;
        float least = n < 4 ? 0.05f : 0.012f;
        List<(int At, double Odds)>? unsure = null;
        for (int i = from; i < to; i++)
        {
            var g = line[i];
            if (g.P2 < least || g.Second.Length != 1 || !IsLatin(g.Second[0]) || page.Plain && g.Second[0] >= '\u0080') continue;
            (unsure ??= new()).Add((i, g.P2 / Math.Max(0.01, g.P)));
        }
        if (unsure == null) return;
        string word = string.Concat(line.GetRange(from, n).Select(g => g.Text));
        if (word.Length != n) return;
        unsure = unsure.OrderByDescending(u => u.Odds).Take(4).ToList();
        var sets = unsure.Select(u => (At: new[] { u.At }, u.Odds)).ToList();
        for (int a = 0; a < unsure.Count; a++)
            for (int b = a + 1; b < unsure.Count; b++) sets.Add((new[] { unsure[a].At, unsure[b].At }, unsure[a].Odds * unsure[b].Odds));
        doubts.Add(new Doubt(line, word, sets.OrderByDescending(s => s.Odds).Select(s =>
        {
            var other = new StringBuilder(word);
            foreach (int i in s.At) other[i - from] = line[i].Second[0];
            return (other.ToString(), s.At);
        }).ToList()));
    }

    /// <summary>Of the uncertain words, those no dictionary knows become the likeliest other word that one does know.</summary>
    private static void KnownWords(List<Doubt> doubts, Page page)
    {
        if (doubts.Count == 0) return;
        var unknown = Speller.Unknown(doubts.Select(d => d.Word), page.Polish);
        var open = doubts.Where(d => unknown.Contains(d.Word)).ToList();
        if (open.Count == 0) return;
        var none = Speller.Unknown(open.SelectMany(d => d.Others.Select(o => o.Word)), page.Polish);
        foreach (var d in open)
        {
            var fix = d.Others.FirstOrDefault(o => !none.Contains(o.Word));
            if (fix.At == null) continue;
            foreach (int i in fix.At) Put(d.Line, i, d.Line[i].Second[0]);
        }
    }

    /// <summary>The letter without its marks (Ł and ł count as L and l).</summary>
    private static char Base(char c) => c switch
    {
        'ł' => 'l', 'Ł' => 'L', 'ı' => 'i', 'ø' => 'o', 'Ø' => 'O', 'đ' => 'd', 'Đ' => 'D',
        _ => c < '\u0080' ? c : c.ToString().Normalize(NormalizationForm.FormD)[0],
    };

    // ------------------------------------------------------------------ right to left

    /// <summary>
    /// A line of Arabic letters as they stand from left to right, put into the order they are read in: everything turned round,
    /// then numbers and words in Latin letters - which run left to right in it too - turned back. Brackets change sides.
    /// </summary>
    public static List<T> ReadingOrder<T>(List<T> standing, Func<T, string> text, Func<T, string, T> with)
    {
        const string open = "()[]{}<>«»‹›", close = ")(][}{><»«›‹";
        var line = new List<T>(standing);
        line.Reverse();
        char C(int i) => text(line[i]) is { Length: > 0 } s ? s[0] : '\0';
        static bool Arabic(char c) => c is >= '\u0600' and <= '\u06ff' or >= '\u0750' and <= '\u077f' or >= '\u08a0' and <= '\u08ff' or >= '\ufb50' and <= '\ufefe';
        static bool Number(char c) => char.IsDigit(c);
        static bool Letter(char c) => char.IsLetter(c) && !Arabic(c);
        static bool Forward(char c) => Number(c) || Letter(c);

        int i = 0;
        while (i < line.Count)
        {
            bool percent = C(i) == '%' && i + 1 < line.Count && Number(C(i + 1));
            if (!Forward(C(i)) && !percent)
            {
                string t = text(line[i]);
                if (t.Length == 1 && open.IndexOf(t[0]) is >= 0 and var at) line[i] = with(line[i], close[at].ToString());
                else if (t.Length > 0 && t[0] >= '\ufb50') line[i] = with(line[i], t.Normalize(NormalizationForm.FormKC)); // (shapes of letters → the letters)
                i++;
                continue;
            }
            int end = percent ? i + 1 : i;
            bool letters = Letter(C(end));
            for (int j = end + 1; j < line.Count && !(Arabic(C(j)) && !Number(C(j))); j++)
            {
                char c = C(j);
                if (!Forward(c)) continue;
                int gap = j - end - 1;
                // numbers belong together only by a separator inside them (12:30, 1,5); words by anything short
                bool joins = gap == 0 || letters || Letter(c) ? gap <= 3 : gap == 1 && C(j - 1) is '.' or ',' or ':' or '/' or '٫' or '٬';
                if (!joins) break;
                end = j;
                letters |= Letter(c);
            }
            line.Reverse(i, end - i + 1);
            i = end + 1;
        }
        return line;
    }
}
