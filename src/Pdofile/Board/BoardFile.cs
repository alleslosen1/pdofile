using Pdofile.Ink;

namespace Pdofile.Board;

/// <summary>The .pdoboard file: a header, then every stroke in z-order in the ink codec's format.</summary>
public static class BoardFile
{
    public const string Extension = ".pdoboard";
    static readonly byte[] Magic = "PDOBOARD1"u8.ToArray();

    public static bool IsBoardPath(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    public static byte[] Serialize(InkStore store)
    {
        var strokes = store.PageStrokes(0).OrderBy(s => s.Seq).ToList();
        var o = new List<byte>(Magic);
        InkCodec.WriteVar(o, (uint)strokes.Count);
        foreach (var s in strokes) InkCodec.Write(o, s);
        return o.ToArray();
    }

    public static List<Stroke> Read(string path)
    {
        var d = File.ReadAllBytes(path);
        if (d.Length < Magic.Length || !d.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new FormatException("This isn't a pdofile blackboard, or it is damaged.");
        int pos = Magic.Length;
        int count = (int)InkCodec.ReadVar(d, ref pos);
        var list = new List<Stroke>();
        var groups = new Dictionary<int, int>();
        for (int i = 0; i < count; i++)
        {
            var s = InkCodec.Read(d, ref pos, 0);
            int g = 0;
            if (s.Group != 0 && !groups.TryGetValue(s.Group, out g)) groups[s.Group] = g = Stroke.NewGroup();
            list.Add(s.Clone(group: g));
        }
        return list;
    }
}
