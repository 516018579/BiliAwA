#nullable enable
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace BiliAwA.UI;

/// <summary>
/// Self-contained QR Code (model 2) encoder and PNG writer, used to show the Bilibili login QR code.
/// Byte mode (UTF-8), error correction level M, versions 1..10 (213 payload bytes max), all eight masks
/// scored with the ISO/IEC 18004 penalty rules, and a hand-written PNG encoder (8-bit truecolour,
/// zlib "stored" deflate blocks). No packages, no external processes, no unsafe code.
/// </summary>
public static class QrCode
{
    private const int QuietModules = 4;   // mandatory light border around the symbol
    private const int MinScale = 6;       // at least 6 device pixels per module
    private const int MinPixels = 340;    // preferred size range for the rendered image
    private const int TargetPixels = 360; // ideal side length
    private const int MaxPixels = 400;    // hard upper bound
    private const int MaxVersion = 10;    // 57x57 modules, 213 payload bytes at level M

    private static readonly byte[] DarkRgb = { 0x0B, 0x0B, 0x10 };  // #0b0b10
    private static readonly byte[] LightRgb = { 0xFF, 0xFF, 0xFF }; // #ffffff

    /// <summary>File name to absolute path, so repeat calls skip encoding entirely.</summary>
    private static readonly ConcurrentDictionary<string, string> Rendered = new(StringComparer.Ordinal);

    /// <summary>
    /// Renders <paramref name="text"/> as a PNG QR code (dark modules #0b0b10 on white, 4-module quiet
    /// zone, integer scale &gt;= 6 px/module, 340-400 px target). Returns the absolute PNG path.
    /// </summary>
    /// <param name="text">Payload to encode (UTF-8, up to 213 bytes at level M).</param>
    /// <param name="cacheKey">Optional stable file name; a hash of the text is used otherwise.</param>
    public static string RenderPng(string text, string? cacheKey = null)
    {
        if (string.IsNullOrEmpty(text))
            throw new ArgumentException("QR payload must not be null or empty.", nameof(text));
        var fileName = FileNameFor(text, cacheKey);
        if (Rendered.TryGetValue(fileName, out var known) && File.Exists(known)) return known;
        var directory = Path.Combine(Path.GetTempPath(), "BiliAwA");
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path))
        {
            var modules = BuildModules(text, out var size);
            var png = EncodePng(modules, size);
            Directory.CreateDirectory(directory);

            // Write a private temp file, then move it into place: two UI threads racing on the same
            // payload produce identical bytes, and nobody sees a half-written PNG that the <img>
            // element would cache as a broken picture.
            var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tmp, png);
                File.Move(tmp, path, overwrite: true);
            }
            finally
            {
                try
                {
                    if (File.Exists(tmp)) File.Delete(tmp);
                }
                catch (IOException)
                {
                    // Best effort; the temp name is unique, so a leftover is harmless.
                }
            }
        }
        Rendered[fileName] = path;
        return path;
    }

    /// <summary>Deterministic, filesystem-safe file name for a payload.</summary>
    private static string FileNameFor(string text, string? cacheKey)
    {
        if (!string.IsNullOrWhiteSpace(cacheKey))
        {
            var safe = new StringBuilder(cacheKey!.Length);
            foreach (var ch in cacheKey)
                safe.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.' ? ch : '_');
            var name = safe.ToString().Trim('.');
            if (name.Length > 64) name = name[..64];
            // Version the file name so a PNG cached by an older build is never reused.
            if (name.Length > 0) return "qr-v2-" + name + ".png";
        }
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return "qr-v2-" + Convert.ToHexString(digest, 0, 8).ToLowerInvariant() + ".png";
    }

    /// <summary>
    /// Builds the module matrix for <paramref name="text"/>; <paramref name="size"/> receives the side
    /// length (4 * version + 17). Index = row * size + column.
    /// </summary>
    private static bool[] BuildModules(string text, out int size)
    {
        var payload = Encoding.UTF8.GetBytes(text);
        var version = ChooseVersion(payload.Length);
        size = version * 4 + 17;
        var codewords = BuildCodewords(payload, version);
        var modules = new bool[size * size];
        var reserved = new bool[size * size]; // function modules plus format/version information
        DrawFunctionPatterns(modules, reserved, size, version);
        PlaceCodewords(modules, reserved, size, codewords);

        // Score every mask; the format information is part of the scored area, so it is written for
        // each candidate before scoring and undone together with the mask.
        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            DrawFormatBits(modules, reserved, size, mask);
            ApplyMask(modules, reserved, size, mask);
            var penalty = Penalty(modules, size);
            ApplyMask(modules, reserved, size, mask); // xor twice restores the codewords
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
        }
        ApplyMask(modules, reserved, size, bestMask);
        DrawFormatBits(modules, reserved, size, bestMask);
        return modules;
    }

    /// <summary>Smallest version whose data capacity fits the payload.</summary>
    private static int ChooseVersion(int byteCount)
    {
        for (var version = 1; version <= MaxVersion; version++)
        {
            var countBits = version <= 9 ? 8 : 16;      // byte-mode character count indicator
            if (byteCount >= 1 << countBits) continue;  // indicator would overflow
            if (4 + countBits + byteCount * 8 <= DataCodewords(version) * 8) return version;
        }
        throw new ArgumentException(
            $"Payload of {byteCount} UTF-8 bytes does not fit a version-{MaxVersion} QR code at level M " +
            $"(max {ByteCapacity(MaxVersion)} bytes).", nameof(byteCount));
    }

    private static int DataCodewords(int version) => TotalCodewords[version] - EcCodewordsTotal[version];

    /// <summary>Byte-mode payload capacity of a version at level M.</summary>
    private static int ByteCapacity(int version) => (DataCodewords(version) * 8 - 4 - (version <= 9 ? 8 : 16)) / 8;

    // --- data codewords: mode, count, terminator, padding, ECC, interleaving ------------

    private static byte[] BuildCodewords(byte[] payload, int version)
    {
        var totalCodewords = TotalCodewords[version];
        var dataCodewords = DataCodewords(version);
        var capacityBits = dataCodewords * 8;

        // MSB-first bit writer over the final codeword array.
        var data = new byte[dataCodewords];
        var bitLength = 0;
        void Put(int value, int bitCount)
        {
            for (var i = bitCount - 1; i >= 0; i--, bitLength++)
                if (((value >> i) & 1) != 0) data[bitLength >> 3] |= (byte)(0x80 >> (bitLength & 7));
        }
        Put(0b0100, 4);                             // byte mode indicator
        Put(payload.Length, version <= 9 ? 8 : 16); // character count
        foreach (var b in payload) Put(b, 8);

        // Terminator: up to four zero bits, then zero-pad to the next byte boundary.
        Put(0, Math.Min(4, capacityBits - bitLength));
        while (bitLength % 8 != 0) Put(0, 1);

        // Fill the remaining capacity with the alternating pad codewords 0xEC / 0x11.
        var offset = bitLength / 8;
        var pad = 0xEC;
        while (offset < dataCodewords)
        {
            data[offset++] = (byte)pad;
            pad ^= 0xEC ^ 0x11;
        }

        // Split into blocks. For versions 1..10 the last few blocks hold one extra byte.
        var blockCount = EcBlocks[version];
        var ecPerBlock = EcCodewordsTotal[version] / blockCount;
        var group2Blocks = totalCodewords % blockCount;
        var group1Blocks = blockCount - group2Blocks;
        var group1Data = dataCodewords / blockCount;
        var dataBlocks = new byte[blockCount][];
        var ecBlocks = new byte[blockCount][];
        var cursor = 0;
        for (var b = 0; b < blockCount; b++)
        {
            var length = b < group1Blocks ? group1Data : group1Data + 1;
            dataBlocks[b] = data[cursor..(cursor + length)];
            ecBlocks[b] = ReedSolomon(dataBlocks[b], ecPerBlock);
            cursor += length;
        }

        // Interleave: one data codeword per block in turn, then the EC codewords the same way.
        var result = new byte[totalCodewords];
        var index = 0;
        var longestBlock = group1Data + (group2Blocks > 0 ? 1 : 0);
        for (var i = 0; i < longestBlock; i++)
            for (var b = 0; b < blockCount; b++)
                if (i < dataBlocks[b].Length) result[index++] = dataBlocks[b][i];
        for (var i = 0; i < ecPerBlock; i++)
            for (var b = 0; b < blockCount; b++)
                result[index++] = ecBlocks[b][i];
        return result;
    }

    /// <summary>Reed-Solomon remainder (EC codewords) for one block over GF(256)/0x11D.</summary>
    private static byte[] ReedSolomon(byte[] data, int ecCodewords)
    {
        var generator = GeneratorPolynomial(ecCodewords);
        var remainder = new byte[ecCodewords];
        foreach (var value in data)
        {
            var factor = (byte)(value ^ remainder[0]);
            Array.Copy(remainder, 1, remainder, 0, ecCodewords - 1);
            remainder[ecCodewords - 1] = 0;
            if (factor == 0) continue;
            var logFactor = GfLog[factor];
            for (var i = 0; i < ecCodewords; i++)
                remainder[i] ^= generator[i] == 0 ? (byte)0 : GfExp[GfLog[generator[i]] + logFactor];
        }
        return remainder;
    }

    /// <summary>Generator polynomial of <paramref name="degree"/> EC codewords, leading 1 dropped.</summary>
    private static byte[] GeneratorPolynomial(int degree)
    {
        var polynomial = new byte[] { 1 };
        for (var i = 0; i < degree; i++)
        {
            var next = new byte[polynomial.Length + 1];
            for (var j = 0; j < polynomial.Length; j++)
            {
                next[j] ^= polynomial[j];                      // multiply by x
                next[j + 1] ^= GfMul(polynomial[j], GfExp[i]); // multiply by alpha^i
            }
            polynomial = next;
        }
        return polynomial[1..];
    }

    // --- module placement -------------------------------------------------------------

    /// <summary>Finder, separator, timing, alignment, format and version patterns.</summary>
    private static void DrawFunctionPatterns(bool[] modules, bool[] reserved, int size, int version)
    {
        DrawFinder(modules, reserved, size, 0, 0);
        DrawFinder(modules, reserved, size, 0, size - 7);
        DrawFinder(modules, reserved, size, size - 7, 0);

        // Timing patterns: alternating modules between the finder patterns.
        for (var i = 8; i < size - 8; i++)
        {
            SetFunction(modules, reserved, size, i, 6, i % 2 == 0);
            SetFunction(modules, reserved, size, 6, i, i % 2 == 0);
        }

        // Alignment patterns overwrite the timing patterns; the finder corners are skipped.
        var centers = AlignmentCenters[version];
        for (var i = 0; i < centers.Length; i++)
            for (var j = 0; j < centers.Length; j++)
            {
                var last = centers.Length - 1;
                if ((i == 0 && j == 0) || (i == 0 && j == last) || (i == last && j == 0)) continue;
                for (var dr = -2; dr <= 2; dr++)
                    for (var dc = -2; dc <= 2; dc++)
                        SetFunction(modules, reserved, size, centers[i] + dr, centers[j] + dc,
                            dr is -2 or 2 || dc is -2 or 2 || (dr == 0 && dc == 0));
            }

        // Placeholder format bits reserve that area; the real bits are written per mask.
        DrawFormatBits(modules, reserved, size, 0);
        if (version >= 7) DrawVersionBits(modules, reserved, size, version);
    }

    /// <summary>One 7x7 finder pattern plus its 1-module separator, clipped at the symbol edge.</summary>
    private static void DrawFinder(bool[] modules, bool[] reserved, int size, int baseRow, int baseCol)
    {
        for (var dr = -1; dr <= 7; dr++)
        {
            var row = baseRow + dr;
            if (row < 0 || row >= size) continue;
            for (var dc = -1; dc <= 7; dc++)
            {
                var col = baseCol + dc;
                if (col < 0 || col >= size) continue;
                var dark =
                    (dr is >= 0 and <= 6 && dc is 0 or 6) ||
                    (dc is >= 0 and <= 6 && dr is 0 or 6) ||
                    (dr is >= 2 and <= 4 && dc is >= 2 and <= 4);
                SetFunction(modules, reserved, size, row, col, dark);
            }
        }
    }

    /// <summary>Writes the 15 format bits (level M + mask) in both copies.</summary>
    private static void DrawFormatBits(bool[] modules, bool[] reserved, int size, int mask)
    {
        var bits = FormatBits(mask);
        for (var i = 0; i < 15; i++)
        {
            var dark = ((bits >> i) & 1) != 0;

            // Vertical strip: bits 0..5 at (0..5, 8), 6..7 at (7..8, 8), 8..14 at the bottom.
            if (i < 6) SetFunction(modules, reserved, size, i, 8, dark);
            else if (i < 8) SetFunction(modules, reserved, size, i + 1, 8, dark);
            else SetFunction(modules, reserved, size, size - 15 + i, 8, dark);

            // Horizontal strip: bits 0..7 right of the finder, 8..14 left of it.
            if (i < 8) SetFunction(modules, reserved, size, 8, size - i - 1, dark);
            else if (i < 9) SetFunction(modules, reserved, size, 8, 15 - i, dark);
            else SetFunction(modules, reserved, size, 8, 15 - i - 1, dark);
        }
        SetFunction(modules, reserved, size, size - 8, 8, true); // always-dark module
    }

    /// <summary>Writes the 18 version bits (BCH(18,6)) in both 3x6 blocks, versions 7 and up.</summary>
    private static void DrawVersionBits(bool[] modules, bool[] reserved, int size, int version)
    {
        var bits = VersionBits(version);
        for (var i = 0; i < 18; i++)
        {
            var dark = ((bits >> i) & 1) != 0;
            var row = i / 3;             // 0..5
            var col = i % 3 + size - 11; // top-right block
            SetFunction(modules, reserved, size, row, col, dark);
            SetFunction(modules, reserved, size, col, row, dark); // mirrored bottom-left block
        }
    }

    /// <summary>Zig-zag placement of the interleaved codeword bits, skipping function modules.</summary>
    private static void PlaceCodewords(bool[] modules, bool[] reserved, int size, byte[] codewords)
    {
        var upward = true;
        var row = size - 1;
        var bitIndex = 7;
        var byteIndex = 0;
        for (var col = size - 1; col > 0; col -= 2)
        {
            if (col == 6) col--; // the vertical timing pattern is not part of the data area
            while (true)
            {
                for (var c = 0; c < 2; c++)
                {
                    var x = col - c;
                    if (reserved[row * size + x]) continue;
                    modules[row * size + x] = byteIndex < codewords.Length &&
                                              ((codewords[byteIndex] >> bitIndex) & 1) != 0;
                    if (--bitIndex == -1)
                    {
                        byteIndex++;
                        bitIndex = 7;
                    }
                }
                row += upward ? -1 : 1;
                if (row < 0 || row >= size)
                {
                    row -= upward ? -1 : 1;
                    upward = !upward;
                    break;
                }
            }
        }
    }

    private static void SetFunction(bool[] modules, bool[] reserved, int size, int row, int col, bool dark)
    {
        var index = row * size + col;
        modules[index] = dark;
        reserved[index] = true;
    }

    private static void ApplyMask(bool[] modules, bool[] reserved, int size, int mask)
    {
        for (var row = 0; row < size; row++)
            for (var col = 0; col < size; col++)
            {
                var index = row * size + col;
                if (!reserved[index] && MaskBit(mask, row, col)) modules[index] = !modules[index];
            }
    }

    /// <summary>The eight data mask predicates (ISO/IEC 18004 table 10).</summary>
    private static bool MaskBit(int mask, int row, int col) => mask switch
    {
        0 => (row + col) % 2 == 0,
        1 => row % 2 == 0,
        2 => col % 3 == 0,
        3 => (row + col) % 3 == 0,
        4 => (row / 2 + col / 3) % 2 == 0,
        5 => (row * col) % 2 + (row * col) % 3 == 0,
        6 => ((row * col) % 2 + (row * col) % 3) % 2 == 0,
        _ => ((row * col) % 3 + (row + col) % 2) % 2 == 0,
    };

    // --- mask penalty rules -----------------------------------------------------------

    private static int Penalty(bool[] modules, int size) =>
        PenaltyRuns(modules, size) + PenaltyBlocks(modules, size) +
        PenaltyFinderLike(modules, size) + PenaltyBalance(modules);

    /// <summary>Rule 1: runs of five or more same-coloured modules (3 + excess, per run).</summary>
    private static int PenaltyRuns(bool[] modules, int size)
    {
        var points = 0;
        for (var line = 0; line < size; line++)
        {
            points += LinePenalty(modules, size, line, horizontal: true);
            points += LinePenalty(modules, size, line, horizontal: false);
        }
        return points;
    }

    private static int LinePenalty(bool[] modules, int size, int line, bool horizontal)
    {
        var points = 0;
        var run = 1;
        var previous = horizontal ? modules[line * size] : modules[line];
        for (var i = 1; i < size; i++)
        {
            var current = horizontal ? modules[line * size + i] : modules[i * size + line];
            if (current == previous)
            {
                run++;
                continue;
            }
            if (run >= 5) points += 3 + (run - 5);
            previous = current;
            run = 1;
        }
        return run >= 5 ? points + 3 + (run - 5) : points;
    }

    /// <summary>Rule 2: every 2x2 block of a single colour (3 points each).</summary>
    private static int PenaltyBlocks(bool[] modules, int size)
    {
        var blocks = 0;
        for (var row = 0; row < size - 1; row++)
            for (var col = 0; col < size - 1; col++)
            {
                var index = row * size + col;
                var dark = 0;
                if (modules[index]) dark++;
                if (modules[index + 1]) dark++;
                if (modules[index + size]) dark++;
                if (modules[index + size + 1]) dark++;
                if (dark is 0 or 4) blocks++;
            }
        return blocks * 3;
    }

    /// <summary>Rule 3: finder-like 1:1:3:1:1 pattern with four light modules on one side.</summary>
    private static int PenaltyFinderLike(bool[] modules, int size)
    {
        const int Forward = 0x5D0; // 10111010000
        const int Reverse = 0x05D; // 00001011101
        var hits = 0;
        for (var line = 0; line < size; line++)
        {
            var bitsRow = 0;
            var bitsCol = 0;
            for (var i = 0; i < size; i++)
            {
                bitsRow = ((bitsRow << 1) & 0x7FF) | (modules[line * size + i] ? 1 : 0);
                if (i >= 10 && (bitsRow == Forward || bitsRow == Reverse)) hits++;
                bitsCol = ((bitsCol << 1) & 0x7FF) | (modules[i * size + line] ? 1 : 0);
                if (i >= 10 && (bitsCol == Forward || bitsCol == Reverse)) hits++;
            }
        }
        return hits * 40;
    }

    /// <summary>Rule 4: deviation of the dark-module ratio from 50%, in 5% steps.</summary>
    private static int PenaltyBalance(bool[] modules)
    {
        var dark = 0;
        foreach (var module in modules)
            if (module) dark++;
        var steps = Math.Abs((int)Math.Ceiling(dark * 100.0 / (modules.Length * 5.0)) - 10);
        return steps * 10;
    }

    // --- BCH codes for format (15,5) and version (18,6) information -------------------

    /// <summary>Format bits for level M: BCH(15,5), generator 0x537, then XOR 0x5412.</summary>
    private static int FormatBits(int mask)
    {
        const int Generator = 0x537;
        var data = mask; // level M contributes 0b00 in the two high bits
        var remainder = data << 10;
        while (BitLength(remainder) - BitLength(Generator) >= 0)
            remainder ^= Generator << (BitLength(remainder) - BitLength(Generator));
        return ((data << 10) | remainder) ^ 0x5412;
    }

    /// <summary>Version bits: BCH(18,6), generator 0x1F25, for versions 7 and up.</summary>
    private static int VersionBits(int version)
    {
        const int Generator = 0x1F25;
        var remainder = version << 12;
        while (BitLength(remainder) - BitLength(Generator) >= 0)
            remainder ^= Generator << (BitLength(remainder) - BitLength(Generator));
        return (version << 12) | remainder;
    }

    /// <summary>Number of significant bits in <paramref name="value"/> (0 for zero).</summary>
    private static int BitLength(int value)
    {
        var bits = 0;
        while (value != 0)
        {
            bits++;
            value >>= 1;
        }
        return bits;
    }

    // --- GF(256) arithmetic (x^8 + x^4 + x^3 + x^2 + 1 = 0x11D) ----------------------

    private static readonly byte[] GfExp;
    private static readonly byte[] GfLog;

    static QrCode()
    {
        GfExp = new byte[512];
        GfLog = new byte[256];
        var value = 1;
        for (var i = 0; i < 255; i++)
        {
            GfExp[i] = (byte)value;
            GfLog[value] = (byte)i;
            value <<= 1;
            if ((value & 0x100) != 0) value ^= 0x11D;
        }
        for (var i = 255; i < 512; i++) GfExp[i] = GfExp[i - 255];
    }

    private static byte GfMul(byte left, byte right) =>
        left == 0 || right == 0 ? (byte)0 : GfExp[GfLog[left] + GfLog[right]];

    // --- version tables (level M, versions 1..10, indexed by version) ------------------

    // Per-version tables at level M, indexed by version: total codewords, EC codewords, block count.
    private static readonly int[] TotalCodewords = { 0, 26, 44, 70, 100, 134, 172, 196, 242, 292, 346 };
    private static readonly int[] EcCodewordsTotal = { 0, 10, 16, 26, 36, 48, 64, 72, 88, 110, 130 };
    private static readonly int[] EcBlocks = { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };

    /// <summary>Alignment pattern centre coordinates per version (empty for version 1).</summary>
    private static readonly int[][] AlignmentCenters =
    {
        Array.Empty<int>(),
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
        new[] { 6, 24, 42 },
        new[] { 6, 26, 46 },
        new[] { 6, 28, 50 },
    };

    // --- PNG output (1-bit indexed colour, 2-entry palette, stored deflate) ------------

    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <summary>Rasterises the symbol with its quiet zone and wraps it in a PNG file.</summary>
    private static byte[] EncodePng(bool[] modules, int size)
    {
        var extent = size + QuietModules * 2;
        var scale = Math.Max(MinScale, (int)Math.Round(TargetPixels / (double)extent));
        while (scale > MinScale && extent * scale > MaxPixels) scale--;
        while (extent * scale < MinPixels && extent * (scale + 1) <= MaxPixels) scale++;
        var pixels = extent * scale;

        // Truecolour 8-bit RGB: an indexed 1-bit PNG is smaller, but image decoders used by the
        // native <img> element do not all accept palette images, so the safe form is written.
        var stride = pixels * 3;
        // Start with a fully white canvas. PNG filter bytes must stay zero, so reset each
        // scanline's first byte after filling; the quiet zone above and below the symbol
        // must remain white rather than falling through to zero-initialised black pixels.
        var raw = new byte[pixels * (stride + 1)];
        Array.Fill(raw, (byte)0xFF);
        for (var y = 0; y < pixels; y++)
        {
            var rowStart = y * (stride + 1);
            raw[rowStart] = 0;
            var moduleRow = y / scale - QuietModules;
            if (moduleRow < 0 || moduleRow >= size) continue; // quiet rows stay white
            var p = rowStart + 1;
            for (var x = 0; x < pixels; x++)
            {
                var moduleCol = x / scale - QuietModules;
                var dark = moduleCol >= 0 && moduleCol < size && modules[moduleRow * size + moduleCol];
                var rgb = dark ? DarkRgb : LightRgb;
                raw[p] = rgb[0];
                raw[p + 1] = rgb[1];
                raw[p + 2] = rgb[2];
                p += 3;
            }
        }

        using var png = new MemoryStream(raw.Length / 4 + 1024);
        png.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
        var header = new byte[13];
        WriteBigEndian(header, 0, (uint)pixels);
        WriteBigEndian(header, 4, (uint)pixels);
        header[8] = 8;  // bit depth
        header[9] = 2;  // colour type: truecolour RGB
        header[10] = 0; // compression: deflate
        header[11] = 0; // filter method
        header[12] = 0; // no interlace
        WriteChunk(png, "IHDR", header);
        WriteChunk(png, "IDAT", ZlibStore(raw));
        WriteChunk(png, "IEND", Array.Empty<byte>());
        return png.ToArray();
    }

    /// <summary>Wraps <paramref name="data"/> in a zlib stream built from stored deflate blocks.</summary>
    private static byte[] ZlibStore(byte[] data)
    {
        using var output = new MemoryStream(data.Length + data.Length / 65535 * 5 + 16);
        output.WriteByte(0x78); // CMF: deflate, 32K window
        output.WriteByte(0x01); // FLG: no preset dictionary, fastest; 0x7801 % 31 == 0
        var offset = 0;
        do
        {
            var length = Math.Min(65535, data.Length - offset);
            var final = offset + length >= data.Length;
            output.WriteByte((byte)(final ? 1 : 0)); // BFINAL and BTYPE = 00 (stored)
            output.WriteByte((byte)length);
            output.WriteByte((byte)(length >> 8));
            output.WriteByte((byte)~length);
            output.WriteByte((byte)(~length >> 8));
            output.Write(data, offset, length);
            offset += length;
        }
        while (offset < data.Length);
        var adler = Adler32(data);
        output.WriteByte((byte)(adler >> 24));
        output.WriteByte((byte)(adler >> 16));
        output.WriteByte((byte)(adler >> 8));
        output.WriteByte((byte)adler);
        return output.ToArray();
    }

    private static uint Adler32(byte[] data)
    {
        const uint Modulus = 65521;
        uint a = 1, b = 0;
        foreach (var value in data)
        {
            a = (a + value) % Modulus;
            b = (b + a) % Modulus;
        }
        return (b << 16) | a;
    }

    private static void WriteChunk(Stream stream, string type, byte[] data)
    {
        var length = new byte[4];
        WriteBigEndian(length, 0, (uint)data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crc = new byte[4];
        WriteBigEndian(crc, 0, Crc32(typeBytes, data));
        stream.Write(crc);
    }

    /// <summary>CRC-32 (ISO 3309) over the chunk type and its payload.</summary>
    private static uint Crc32(byte[] type, byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in type) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        foreach (var value in data) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var i = 0; i < 256; i++)
        {
            var value = (uint)i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }

    private static void WriteBigEndian(byte[] buffer, int offset, uint value)
    {
        buffer[offset] = (byte)(value >> 24);
        buffer[offset + 1] = (byte)(value >> 16);
        buffer[offset + 2] = (byte)(value >> 8);
        buffer[offset + 3] = (byte)value;
    }
}
