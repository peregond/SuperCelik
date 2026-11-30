using System.Linq;
using System.Text;

namespace SerbiaID;

/// Reading the vehicle registration card over PC/SC. STATUS: written from the specification (docs/cards-research.md);
/// the application names are not published; the way to open it comes from static analysis of MUP's own reader library and
/// has not been confirmed on a card yet. Use the diagnostic mode (CardDiag) when a card is not read.
public static class VehicleCard
{
    /// One way MUP's own reader opens the card: three SELECTs by name in a row. Third is sent with P2=0C.
    public sealed class Route
    {
        public readonly string Manager, Second, Third;
        public Route(string manager, string second, string third) { Manager = manager; Second = second; Third = third; }
    }

    /// The three ways, in the order the reader tries them: the first whose manager can be selected is the card's.
    /// Taken from static analysis of MUP's eVehicleRegistrationAPI.dll (docs/cards-research.md).
    public static readonly Route[] Routes =
    {
        new Route("A0000001510000", "A000000077010800070000FE00000100", "A000000077010800070000FE0000ADF2"),
        new Route("A000000003000000", "F381000002534552564C040201", "A000000077010800070000FE0000ADF2"),
        new Route("A000000018434D00", "A0000000183414010065564C2D303031", "A00000001865564C2D303031"),
    };

    /// Beginnings of those names, for the diagnostics only: the first real card's ATR says it selects by partial name.
    public static readonly string[] PartialPrefixes = { "F381000002", "A000000077", "A000000018", "A000000003", "A000000151" };

    /// SELECT forms for a file. MUP's reader sends the first one; the others are fallbacks.
    internal static readonly (byte P1, byte P2, bool Le)[] FileSelectForms = { (0x02, 0x04, false), (0x02, 0x04, true), (0x00, 0x00, true), (0x00, 0x0C, false) };

    /// MUP's reader reads this much first to learn how long the file is.
    private const int HeaderLength = 0x20;

    /// SELECT by name the way MUP's reader sends it: no Le.
    internal static byte[] SelectByName(string aid, byte p2) => Apdu(0, 0xA4, 4, p2, Compat.FromHex(aid));

    /// EF.Registration_A/B/C (data, signature, issuer certificate); directive III.10 and MUP SDK table.
    public static readonly ushort[] DataFiles = { 0xD001, 0xD011, 0xD021 };
    public static readonly ushort[] SignatureFiles = { 0xE001, 0xE011, 0xE021 };
    public static readonly ushort[] CertificateFiles = { 0xC001, 0xC011, 0xC021 };

    internal static byte[] Apdu(byte cla, byte ins, byte p1, byte p2, byte[] data = null, int? le = null)
    {
        var l = new List<byte> { cla, ins, p1, p2 };
        if (data != null && data.Length > 0) { l.Add((byte)data.Length); l.AddRange(data); }
        if (le != null) l.Add((byte)le.Value);
        return l.ToArray();
    }

    /// Opens the registration application with the first of the three sequences the card accepts completely.
    /// Only SELECT is sent: nothing is authenticated or written. Returns the last name selected, or null.
    public static string SelectApplication(CardSession s)
    {
        foreach (var route in Routes)
            if (Selects(s, route.Manager, 0) && Selects(s, route.Second, 0) && Selects(s, route.Third, 0x0C)) return route.Third;
        return null;
    }

    private static bool Selects(CardSession s, string aid, byte p2) => s.TxFollow(SelectByName(aid, p2)).Sw == 0x9000;

    /// SELECT an EF, trying the forms in order. Returns what the card answered with (often nothing), or null when refused.
    private static byte[] SelectFile(CardSession s, ushort fid, out int sw)
    {
        var id = new[] { (byte)(fid >> 8), (byte)fid };
        sw = 0;
        foreach (var f in FileSelectForms)
        {
            var r = s.TxFollow(Apdu(0, 0xA4, f.P1, f.P2, id, f.Le ? 0 : (int?)null));
            sw = r.Sw;
            if (r.Sw == 0x9000) return r.Data;
        }
        return null;
    }

    /// Length of a file's content told by its first bytes: the BER objects one after another, up to the zero padding.
    /// 0 = cannot tell.
    public static int DeclaredLength(byte[] head)
    {
        int pos = 0, end = 0;
        while (pos < head.Length)
        {
            byte first = head[pos];
            if (first == 0x00 || first == 0xFF) break;
            pos++;
            if ((first & 0x1F) == 0x1F)
            {
                while (pos < head.Length && (head[pos] & 0x80) != 0) pos++;
                pos++;
            }
            if (pos >= head.Length) return 0;
            int length = head[pos++];
            if (length >= 0x80)
            {
                int n = length & 0x7F;
                if (n < 1 || n > 2 || pos + n > head.Length) return 0;
                length = 0;
                for (int i = 0; i < n; i++) length = length << 8 | head[pos++];
            }
            pos += length;
            end = pos;
        }
        return end <= 8192 ? end : 0;
    }

    /// SELECT an EF by identifier inside the current application and read it whole.
    public static byte[] ReadEf(CardSession s, ushort fid)
    {
        var fcp = SelectFile(s, fid, out int sw);
        if (fcp == null) throw new CardException($"Select file {fid:X4}: {sw:X4}");
        int size = FcpSize(fcp);
        var o = new List<byte>();
        if (size == 0)
        {
            var head = s.Tx(Apdu(0, 0xB0, 0, 0, null, HeaderLength));
            if (head.Sw != 0x9000 && head.Sw >> 8 != 0x62) throw new CardException($"Read {fid:X4}: {head.Sw:X4}");
            o.AddRange(head.Data);
            size = DeclaredLength(head.Data);
        }
        int limit = size > 0 ? size : 4096;
        while (o.Count < limit)
        {
            int n = Math.Min(0xE0, limit - o.Count);
            var r = s.Tx(Apdu(0, 0xB0, (byte)(o.Count >> 8), (byte)o.Count, null, n));
            if (r.Sw != 0x9000 && !(r.Sw >> 8 == 0x62)) { if (size > 0 || o.Count == 0) throw new CardException($"Read {fid:X4}: {r.Sw:X4}"); break; }
            o.AddRange(r.Data);
            if (r.Data.Length == 0) break;
        }
        return o.Count > limit ? o.GetRange(0, limit).ToArray() : o.ToArray();
    }

    /// File size from the FCP/FCI: tag 80 (data bytes) or 81 inside 62 / 6F. 0 = not given.
    public static int FcpSize(byte[] fcp)
    {
        if (fcp == null || fcp.Length == 0) return 0;
        var t = Ber.Parse(fcp);
        if (t == null) return 0;
        return FindSize(t);
    }

    private static int FindSize(List<Tlv> nodes)
    {
        foreach (var n in nodes)
        {
            if ((n.Tag == 0x80 || n.Tag == 0x81) && n.Value.Length >= 1 && n.Value.Length <= 3)
            { int v = 0; foreach (var b in n.Value) v = v << 8 | b; return v; }
            if (n.Constructed) { int v = FindSize(n.Children); if (v > 0) return v; }
        }
        return 0;
    }

    public static VehicleData Read(PcscService pc, string reader)
    {
        using (var s = pc.Connect(reader))
        {
            if (SelectApplication(s) == null)
                throw new CardException(Loc.T("cardUnknown"));
            var files = new List<byte[]>();
            foreach (var fid in DataFiles)
            {
                try { files.Add(ReadEf(s, fid)); }
                catch (CardException) when (files.Count > 0) { }   // B and C are optional; A is required
            }
            if (files.Count == 0) throw new CardException("No registration data files");
            return VehicleParser.Parse(files);
        }
    }
}
