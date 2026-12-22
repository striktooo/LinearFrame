using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

/// <summary>
/// Used by fetch-deps.ps1 (compiled by PowerShell itself): packs PaddleOCR's models for LinearFrame.
/// * Halve: the weights are stored as 16-bit instead of 32-bit numbers - half the download, the same readings. A "Cast"
///   node turns each of them back into 32 bits; ONNX Runtime does that once, while it loads the model, so reading is
///   exactly as fast as with the original file.
/// * Dictionary: the letters a recogniser knows, taken out of the .yml file next to it, one per line.
/// An ONNX file is a protobuf message; only the few fields that hold weights are touched, everything else is copied.
/// </summary>
public static class OcrModels
{
    private const int Float = 1, Float16 = 10;       // TensorProto.DataType
    private const int SmallestWorthIt = 2048;        // bytes; the small ones stay as they are

    // ---------------------------------------------------------------- protobuf

    private struct Field { public int Number, Wire, Start, BodyStart, End; public ulong Value; }

    private static ulong Varint(byte[] b, ref int i)
    {
        ulong r = 0;
        for (int s = 0; ; s += 7)
        {
            byte c = b[i++];
            r |= (ulong)(c & 127) << s;
            if (c < 128) return r;
        }
    }

    private static List<Field> Fields(byte[] b, int start, int end)
    {
        var list = new List<Field>();
        int i = start;
        while (i < end)
        {
            var f = new Field { Start = i };
            ulong key = Varint(b, ref i);
            f.Number = (int)(key >> 3);
            f.Wire = (int)(key & 7);
            f.BodyStart = i;
            switch (f.Wire)
            {
                case 0: f.Value = Varint(b, ref i); break;
                case 1: i += 8; break;
                case 5: i += 4; break;
                case 2:
                    int n = checked((int)Varint(b, ref i));
                    f.BodyStart = i;
                    i += n;
                    break;
                default: throw new InvalidDataException("Not a protobuf file this tool understands");
            }
            if (i > end) throw new InvalidDataException("Cut-off protobuf file");
            f.End = i;
            list.Add(f);
        }
        return list;
    }

    private static void PutVarint(Stream s, ulong v)
    {
        while (v > 127) { s.WriteByte((byte)(v & 127 | 128)); v >>= 7; }
        s.WriteByte((byte)v);
    }

    private static void PutBytes(Stream s, int field, byte[] body, int from, int count)
    {
        PutVarint(s, (ulong)(field << 3 | 2));
        PutVarint(s, (ulong)count);
        s.Write(body, from, count);
    }

    private static void PutBytes(Stream s, int field, byte[] body) { PutBytes(s, field, body, 0, body.Length); }
    private static void PutText(Stream s, int field, string text) { PutBytes(s, field, Encoding.UTF8.GetBytes(text)); }
    private static void PutNumber(Stream s, int field, ulong value) { PutVarint(s, (ulong)(field << 3)); PutVarint(s, value); }

    // ---------------------------------------------------------------- weights

    /// <summary>A TensorProto with its 32-bit weights as 16-bit ones, or null when it isn't one worth changing.</summary>
    private static byte[] HalfTensor(byte[] b, int start, int end, string newName)
    {
        var fields = Fields(b, start, end);
        int raw = -1;
        bool isFloat = false;
        for (int k = 0; k < fields.Count; k++)
        {
            if (fields[k].Number == 2) isFloat = fields[k].Value == Float;
            if (fields[k].Number == 9) raw = k;
        }
        if (!isFloat || raw < 0 || fields[raw].End - fields[raw].BodyStart < SmallestWorthIt) return null;

        int from = fields[raw].BodyStart, count = (fields[raw].End - from) / 4;
        var half = new byte[count * 2];
        for (int k = 0; k < count; k++)
        {
            float v = BitConverter.ToSingle(b, from + k * 4);
            if (float.IsNaN(v) || Math.Abs(v) > 60000) return null; // does not fit into 16 bits
            short h = BitConverter.HalfToInt16Bits((Half)v);
            half[k * 2] = (byte)h;
            half[k * 2 + 1] = (byte)(h >> 8);
        }
        var o = new MemoryStream();
        foreach (var f in fields)
        {
            if (f.Number == 2) PutNumber(o, 2, Float16);
            else if (f.Number == 9) PutBytes(o, 9, half);
            else if (f.Number == 8) PutText(o, 8, newName);
            else o.Write(b, f.Start, f.End - f.Start);
        }
        return o.ToArray();
    }

    /// <summary>NodeProto: output = Cast(input) to 32 bits.</summary>
    private static byte[] CastNode(string input, string output)
    {
        var to = new MemoryStream();
        PutText(to, 1, "to");
        PutNumber(to, 3, Float);
        PutNumber(to, 20, 2); // AttributeProto.INT
        var o = new MemoryStream();
        PutText(o, 1, input);
        PutText(o, 2, output);
        PutText(o, 3, "widen " + output);
        PutText(o, 4, "Cast");
        PutBytes(o, 5, to.ToArray());
        return o.ToArray();
    }

    private static string Text(byte[] b, Field f) { return Encoding.UTF8.GetString(b, f.BodyStart, f.End - f.BodyStart); }

    /// <summary>A "Constant" node holding weights: the same node with 16-bit ones, or null when there is nothing to change.</summary>
    private static byte[] HalfConstant(byte[] b, Field node, out string output)
    {
        output = null;
        var fields = Fields(b, node.BodyStart, node.End);
        string op = null;
        foreach (var f in fields)
        {
            if (f.Number == 4) op = Text(b, f);
            if (f.Number == 2) output = Text(b, f);
        }
        if (op != "Constant") return null;
        var o = new MemoryStream();
        bool changed = false;
        foreach (var f in fields)
        {
            if (f.Number == 2) { PutText(o, 2, output + "/half"); continue; }
            if (f.Number == 5)
            {
                var attribute = new MemoryStream();
                foreach (var g in Fields(b, f.BodyStart, f.End))
                {
                    byte[] t = g.Number == 5 ? HalfTensor(b, g.BodyStart, g.End, output + "/half") : null;
                    if (t != null) { PutBytes(attribute, 5, t); changed = true; }
                    else attribute.Write(b, g.Start, g.End - g.Start);
                }
                PutBytes(o, 5, attribute.ToArray());
                continue;
            }
            o.Write(b, f.Start, f.End - f.Start);
        }
        return changed ? o.ToArray() : null;
    }

    public static void Halve(string source, string target)
    {
        byte[] b = File.ReadAllBytes(source);
        var model = new MemoryStream();
        foreach (var top in Fields(b, 0, b.Length))
        {
            if (top.Number != 7) { model.Write(b, top.Start, top.End - top.Start); continue; } // everything but the graph
            var first = new MemoryStream();  // the nodes that widen the weights come before all others
            var rest = new MemoryStream();
            foreach (var f in Fields(b, top.BodyStart, top.End))
            {
                if (f.Number == 5) // a weight
                {
                    string name = null;
                    foreach (var g in Fields(b, f.BodyStart, f.End)) if (g.Number == 8) name = Text(b, g);
                    byte[] t = name == null ? null : HalfTensor(b, f.BodyStart, f.End, name + "/half");
                    if (t != null)
                    {
                        PutBytes(rest, 5, t);
                        PutBytes(first, 1, CastNode(name + "/half", name));
                        continue;
                    }
                }
                else if (f.Number == 1) // a node
                {
                    string output;
                    byte[] t = HalfConstant(b, f, out output);
                    if (t != null)
                    {
                        PutBytes(rest, 1, t);
                        PutBytes(rest, 1, CastNode(output + "/half", output));
                        continue;
                    }
                }
                rest.Write(b, f.Start, f.End - f.Start);
            }
            first.Write(rest.GetBuffer(), 0, (int)rest.Length);
            PutBytes(model, 7, first.GetBuffer(), 0, (int)first.Length);
        }
        File.WriteAllBytes(target, model.ToArray());
    }

    // ---------------------------------------------------------------- letters

    /// <summary>The "character_dict" list of an inference.yml: one letter per line, in the recogniser's order.</summary>
    public static int Dictionary(string yml, string target)
    {
        var letters = new List<string>();
        bool on = false;
        foreach (var raw in File.ReadAllText(yml, Encoding.UTF8).Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Trim() == "character_dict:") { on = true; continue; }
            if (!on) continue;
            int dash = line.IndexOf("- ", StringComparison.Ordinal);
            if (dash < 0 || line.Substring(0, dash).Trim(' ').Length > 0) break;
            string c = line.Substring(dash + 2);
            if (c.Length >= 2 && c[0] == '\'' && c[c.Length - 1] == '\'') c = c.Substring(1, c.Length - 2).Replace("''", "'");
            else if (c.Length >= 2 && c[0] == '"' && c[c.Length - 1] == '"') c = Unescape(c.Substring(1, c.Length - 2));
            if (c.Length == 0 || c.IndexOf('\n') >= 0) throw new InvalidDataException("An empty letter in " + yml);
            letters.Add(c);
        }
        if (letters.Count < 100) throw new InvalidDataException("No letters found in " + yml);
        File.WriteAllText(target, string.Join("\n", letters) + "\n", new UTF8Encoding(false));
        return letters.Count;
    }

    /// <summary>The escapes YAML writes inside double quotes.</summary>
    private static string Unescape(string s)
    {
        var o = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\') { o.Append(s[i]); continue; }
            char c = s[++i];
            int digits = c == 'x' ? 2 : c == 'u' ? 4 : c == 'U' ? 8 : 0;
            if (digits > 0) { o.Append(char.ConvertFromUtf32(Convert.ToInt32(s.Substring(i + 1, digits), 16))); i += digits; }
            else if (c == '_') o.Append('\u00a0');
            else if (c == 'N') o.Append('\u0085');
            else if (c == 'L') o.Append('\u2028');
            else if (c == 'P') o.Append('\u2029');
            else if (c == 't') o.Append('\t');
            else if (c == '0') o.Append('\0');
            else if (c == 'e') o.Append('\u001b');
            else o.Append(c); // \\  \"  \/
        }
        return o.ToString();
    }
}
