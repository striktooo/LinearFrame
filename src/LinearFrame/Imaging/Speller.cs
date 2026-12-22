using System.Runtime.InteropServices;
using LinearFrame.Core;

namespace LinearFrame.Imaging;

/// <summary>
/// The spelling dictionaries built into Windows (ISpellChecker: offline, the ones Edge and Office use) - Polish and English,
/// where installed. Only ever asked which words exist; <see cref="OcrFix"/> decides what to do about it.
/// </summary>
internal static unsafe class Speller
{
    private static readonly Guid ClsidFactory = new("7AB36653-1796-484B-BDFA-E74F1DB7C1DC");
    private static readonly Guid IidFactory = new("8E018A9D-2415-4677-BF08-794EA61F94BB");
    private static readonly object Gate = new();
    private static IntPtr _pl, _en;
    private static bool _tried;

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint coinit);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr obj);

    private static void* Slot(IntPtr obj, int i) => (*(void***)obj)[i];
    private static void Release(IntPtr p) { if (p != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(p, 2))(p); }

    /// <summary>
    /// Those of the words the dictionary doesn't know. All of them are asked about at once: the dictionary may live in
    /// another process, and every question is a trip there. Without the dictionary - or without an answer - all count as known.
    /// </summary>
    public static HashSet<string> Unknown(IEnumerable<string> words, bool polish)
    {
        // the dictionaries live in the shared (multi-threaded) COM apartment: a UI thread hands the question over
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return Task.Run(() => Unknown(words, polish)).GetAwaiter().GetResult();
        var unknown = new HashSet<string>();
        lock (Gate)
        {
            try
            {
                Ensure();
                var checker = polish ? _pl : _en;
                if (checker == IntPtr.Zero) return unknown;
                // a word in capitals is looked up as a name: "ŁÓDŹ" -> "Łódź"
                var forms = new Dictionary<string, List<string>>();
                foreach (var word in words.Distinct())
                {
                    string form = word.Length > 1 && word.All(char.IsUpper) ? word[0] + word[1..].ToLowerInvariant() : word;
                    if (!forms.TryGetValue(form, out var list)) forms[form] = list = new List<string>();
                    list.Add(word);
                }
                if (forms.Count == 0) return unknown;
                string text = string.Join("\n", forms.Keys);
                foreach (var (start, length) in Errors(checker, text))
                {
                    // (the word the error is in)
                    int from = start == 0 ? 0 : text.LastIndexOf('\n', start - 1) + 1, to = text.IndexOf('\n', start);
                    if (forms.TryGetValue(text[from..(to < 0 ? text.Length : to)], out var list)) unknown.UnionWith(list);
                }
            }
            catch (Exception ex) { Log.Warn("Spelling: " + ex.Message); }
        }
        return unknown;
    }

    private static void Ensure()
    {
        if (_tried) return;
        _tried = true;
        CoInitializeEx(IntPtr.Zero, 0); // multi-threaded; "already" or "another mode" are fine too
        if (CoCreateInstance(ClsidFactory, IntPtr.Zero, 1, IidFactory, out var factory) != 0 || factory == IntPtr.Zero)
        {
            Log.Info("Spelling: no Windows spell checker");
            return;
        }
        try
        {
            _pl = Create(factory, "pl-PL");
            _en = Create(factory, "en-US");
        }
        finally { Release(factory); }
        Log.Info($"Spelling: Polish {(_pl != IntPtr.Zero ? "yes" : "no")}, English {(_en != IntPtr.Zero ? "yes" : "no")}");
    }

    /// <summary>ISpellCheckerFactory: IsSupported (4), CreateSpellChecker (5).</summary>
    private static IntPtr Create(IntPtr factory, string tag)
    {
        int supported = 0;
        IntPtr checker = IntPtr.Zero;
        fixed (char* t = tag)
        {
            if (((delegate* unmanaged[Stdcall]<IntPtr, char*, int*, int>)Slot(factory, 4))(factory, t, &supported) != 0 || supported == 0) return IntPtr.Zero;
            if (((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)Slot(factory, 5))(factory, t, &checker) != 0) return IntPtr.Zero;
        }
        return checker;
    }

    /// <summary>ISpellChecker.Check (4): where the errors are.</summary>
    private static List<(int Start, int Length)> Errors(IntPtr checker, string text)
    {
        var found = new List<(int, int)>();
        IntPtr errors = IntPtr.Zero;
        fixed (char* t = text)
            if (((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr*, int>)Slot(checker, 4))(checker, t, &errors) != 0 || errors == IntPtr.Zero) return found;
        try
        {
            while (true)
            {
                IntPtr error = IntPtr.Zero;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(errors, 3))(errors, &error); // IEnumSpellingError.Next
                if (hr != 0 || error == IntPtr.Zero) return found;
                uint start = 0, length = 0;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Slot(error, 3))(error, &start);              // ISpellingError.StartIndex
                ((delegate* unmanaged[Stdcall]<IntPtr, uint*, int>)Slot(error, 4))(error, &length);             // ISpellingError.Length
                Release(error);
                if (start < text.Length) found.Add(((int)start, (int)length));
            }
        }
        finally { Release(errors); }
    }
}
