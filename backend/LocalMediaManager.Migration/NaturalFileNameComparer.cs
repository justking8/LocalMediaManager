namespace LocalMediaManager.Migration;

/// <summary>
/// Locale-independent natural numeric string comparer for file names and paths
/// (e.g. 1.jpg &lt; 2.jpg &lt; 10.jpg &lt; 18.jpg, ABC-1.jpg &lt; ABC-2.jpg &lt; ABC-10.jpg).
/// Compares digit runs by value without integer-overflow limits.
/// </summary>
public sealed class NaturalFileNameComparer : IComparer<string>
{
    public static NaturalFileNameComparer Instance { get; } = new(extractFileName: false);
    public static NaturalFileNameComparer FileNameInstance { get; } = new(extractFileName: true);

    private readonly bool extractFileName;

    private NaturalFileNameComparer(bool extractFileName) => this.extractFileName = extractFileName;

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        ReadOnlySpan<char> left = extractFileName ? ExtractFileName(x.AsSpan()) : x.AsSpan();
        ReadOnlySpan<char> right = extractFileName ? ExtractFileName(y.AsSpan()) : y.AsSpan();
        int cmp = CompareNatural(left, right);
        if (cmp != 0 || !extractFileName) return cmp;
        return CompareNatural(x.AsSpan(), y.AsSpan());
    }

    /// <summary>
    /// Chooses the best sort key for a movie Preview/still asset:
    /// previously imported LocalSidecar rows keep their original source path in SourceUrl
    /// even after being renamed to -preview-XX, so sorting by the original file name
    /// automatically restores 1.jpg..18.jpg order on existing databases without touching files.
    /// </summary>
    public static string EffectivePreviewSortName(string? filePath, string? sourceUrl, string? sourceProvider)
    {
        if (!string.IsNullOrWhiteSpace(sourceProvider)
            && sourceProvider.StartsWith("LocalSidecar", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(sourceUrl)
            && !sourceUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !sourceUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            string sourceName = ExtractFileName(sourceUrl.AsSpan()).ToString();
            if (sourceName.Length > 0) return sourceName;
        }
        return ExtractFileName((filePath ?? string.Empty).AsSpan()).ToString();
    }

    private static ReadOnlySpan<char> ExtractFileName(ReadOnlySpan<char> value)
    {
        if (value.IsEmpty) return value;
        int sep = value.LastIndexOfAny('/', '\\');
        return sep >= 0 && sep + 1 < value.Length ? value[(sep + 1)..] : value;
    }

    private static int CompareNatural(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        int i = 0;
        int j = 0;
        while (i < left.Length && j < right.Length)
        {
            char lc = left[i];
            char rc = right[j];
            if (IsAsciiDigit(lc) && IsAsciiDigit(rc))
            {
                int lStart = i;
                while (i < left.Length && IsAsciiDigit(left[i])) i++;
                int rStart = j;
                while (j < right.Length && IsAsciiDigit(right[j])) j++;

                ReadOnlySpan<char> lDigits = left[lStart..i];
                ReadOnlySpan<char> rDigits = right[rStart..j];
                ReadOnlySpan<char> lTrim = TrimLeadingZeros(lDigits);
                ReadOnlySpan<char> rTrim = TrimLeadingZeros(rDigits);

                int lenCmp = lTrim.Length.CompareTo(rTrim.Length);
                if (lenCmp != 0) return lenCmp;
                int valCmp = lTrim.CompareTo(rTrim, StringComparison.Ordinal);
                if (valCmp != 0) return valCmp;
                int rawLenCmp = lDigits.Length.CompareTo(rDigits.Length);
                if (rawLenCmp != 0) return rawLenCmp;
                continue;
            }

            char lu = char.ToUpperInvariant(lc);
            char ru = char.ToUpperInvariant(rc);
            if (lu != ru) return lu.CompareTo(ru);
            i++;
            j++;
        }

        int remCmp = (left.Length - i).CompareTo(right.Length - j);
        return remCmp != 0 ? remCmp : left.CompareTo(right, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAsciiDigit(char ch) => (uint)(ch - '0') <= 9;

    private static ReadOnlySpan<char> TrimLeadingZeros(ReadOnlySpan<char> digits)
    {
        int idx = 0;
        while (idx < digits.Length - 1 && digits[idx] == '0') idx++;
        return digits[idx..];
    }
}
