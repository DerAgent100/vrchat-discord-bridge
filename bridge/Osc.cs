using System.Buffers.Binary;
using System.Text;

namespace VRChatBridge;

/// Minimales OSC: nur die Typen, die VRChat für Avatar-Parameter nutzt.
public static class Osc
{
    public static IEnumerable<(string Address, object Value)> Parse(byte[] data) => Parse(data, 0, data.Length);

    static IEnumerable<(string, object)> Parse(byte[] d, int start, int end)
    {
        int pos = start;
        string address = ReadString(d, ref pos, end);
        if (address == "#bundle")
        {
            pos += 8; // Zeitstempel
            while (pos + 4 <= end)
            {
                int len = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(pos));
                pos += 4;
                if (len <= 0 || len > end - pos) yield break;
                foreach (var m in Parse(d, pos, pos + len)) yield return m;
                pos += len;
            }
            yield break;
        }
        if (address == null || !address.StartsWith('/')) yield break;
        string tags = ReadString(d, ref pos, end);
        if (tags == null || tags.Length < 2) yield break;

        object value = tags[1] switch
        {
            'T' => true,
            'F' => false,
            'i' when pos + 4 <= end => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(pos)),
            'f' when pos + 4 <= end => BinaryPrimitives.ReadSingleBigEndian(d.AsSpan(pos)),
            's' => ReadString(d, ref pos, end),
            _ => null
        };
        if (value != null) yield return (address, value);
    }

    static string ReadString(byte[] d, ref int pos, int end)
    {
        if (pos >= end) return null;
        int zero = Array.IndexOf(d, (byte)0, pos, end - pos);
        if (zero < 0) return null;
        string s = Encoding.UTF8.GetString(d, pos, zero - pos);
        pos += (zero - pos + 4) & ~3;
        return s;
    }

    public static byte[] Bool(string address, bool value)
    {
        var bytes = new List<byte>();
        Add(bytes, address);
        Add(bytes, value ? ",T" : ",F");
        return bytes.ToArray();
    }

    public static byte[] Int(string address, int value)
    {
        var bytes = new List<byte>();
        Add(bytes, address);
        Add(bytes, ",i");
        var number = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, value);
        bytes.AddRange(number);
        return bytes.ToArray();
    }

    static void Add(List<byte> bytes, string s)
    {
        bytes.AddRange(Encoding.UTF8.GetBytes(s));
        do bytes.Add(0); while (bytes.Count % 4 != 0);
    }
}
