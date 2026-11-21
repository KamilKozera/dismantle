using Dimmer.Config;
using Dimmer.Core;

namespace Dimmer.Text;

/// <summary>Jedno słowo z OCR (współrzędne ekranu).</summary>
internal sealed record OcrWordInfo(string Text, RectD Rect);

/// <summary>Jedna linia z OCR.</summary>
internal sealed class OcrLineInfo
{
    public OcrLineInfo(List<OcrWordInfo> words)
    {
        Words = words.OrderBy(w => w.Rect.Left).ToList();
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (var w in Words)
        {
            l = Math.Min(l, w.Rect.Left);
            t = Math.Min(t, w.Rect.Top);
            r = Math.Max(r, w.Rect.Right);
            b = Math.Max(b, w.Rect.Bottom);
        }
        Rect = new RectD(l, t, r, b);
    }

    public List<OcrWordInfo> Words { get; }
    public RectD Rect { get; }
    public double Height => Rect.Height;
    public string Text => string.Join(' ', Words.Select(w => w.Text));
    public int Paragraph { get; set; } = -1;
}

/// <summary>Akapit: linie leżące blisko siebie, tej samej wielkości, w jednej kolumnie.</summary>
internal sealed class TextParagraph
{
    public required List<List<OcrLineInfo>> Rows { get; init; }   // wiersze od góry; w wierszu fragmenty od lewej
    public required List<OcrWordInfo> Words { get; init; }         // słowa w kolejności czytania
    public required List<int> WordRow { get; init; }               // numer wiersza dla każdego słowa
    public required RectD Rect { get; init; }
    public required double LineHeight { get; init; }

    public RectD RowRect(int row) => Union(Rows[row].Select(l => l.Rect));

    public static RectD Union(IEnumerable<RectD> rects)
    {
        double l = double.MaxValue, t = double.MaxValue, r = double.MinValue, b = double.MinValue;
        foreach (var x in rects)
        {
            l = Math.Min(l, x.Left);
            t = Math.Min(t, x.Top);
            r = Math.Max(r, x.Right);
            b = Math.Max(b, x.Bottom);
        }
        return l == double.MaxValue ? default : new RectD(l, t, r, b);
    }
}

/// <summary>Wynik OCR dla jednego zrzutu: linie pogrupowane w akapity.</summary>
internal sealed class TextSnapshot
{
    public required RectD Region { get; init; }
    public required List<OcrLineInfo> Lines { get; init; }
    public required List<TextParagraph> Paragraphs { get; init; }
    /// <summary>Odciski kafelków zrzutu, z którego powstał wynik (do wykrywania zmian na ekranie).</summary>
    public required ulong[] Tiles { get; init; }
}

/// <summary>Zaznaczony fragment tekstu: prostokąty do rozjaśnienia (1–3).</summary>
internal sealed class TextSelection
{
    public required TextUnit Unit { get; init; }
    public required List<RectD> Rects { get; init; }
    public required RectD Bounds { get; init; }
    public required double LineHeight { get; init; }
    /// <summary>Punkt wewnątrz fragmentu — do odnalezienia go po ponownym OCR.</summary>
    public required double AnchorX { get; init; }
    public required double AnchorY { get; init; }
    public string Text { get; init; } = string.Empty;

    public bool SameAs(TextSelection? other)
    {
        if (other is null || other.Unit != Unit || other.Rects.Count != Rects.Count) return false;
        for (int i = 0; i < Rects.Count; i++)
            if (!Rects[i].CloseTo(other.Rects[i], 1.5)) return false;
        return true;
    }
}

/// <summary>
/// Zamienia surowe linie z OCR na akapity i zdania oraz wybiera fragment pod kursorem.
/// Wszystko na heurystykach odległości — bez wiedzy o tym, jaki program wyświetla tekst.
/// </summary>
internal static class TextLayout
{
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        // polskie
        "np", "m.in", "itd", "itp", "tzn", "tj", "ok", "ul", "al", "dr", "prof", "mgr", "inż", "hab", "św", "godz",
        "min", "max", "nr", "str", "s", "r", "w", "wg", "ww", "jw", "zob", "por", "tel", "cdn", "ds", "ang", "łac",
        "gr", "tys", "mln", "mld", "zł", "pkt", "rys", "tab", "tzw", "wyd", "red", "oprac", "przyp", "ryc", "poz",
        "lit", "ust", "art", "par", "pt", "im", "płk", "gen", "ks", "bp", "doc", "lek", "n.p.m", "p.n.e", "n.e",
        // angielskie
        "e.g", "i.e", "etc", "vs", "mr", "mrs", "ms", "fig", "no", "vol", "ch", "cf", "approx", "dept", "est", "jr", "sr", "st",
    };

    // ---------------- Budowanie akapitów ----------------

    public static TextSnapshot Build(RectD region, List<OcrLineInfo> raw, ulong[] tiles)
    {
        var lines = raw.Where(l => l.Height >= 5 && l.Rect.Width >= 3 && l.Words.Any(w => w.Text.Any(char.IsLetterOrDigit)))
                       .OrderBy(l => l.Rect.Top).ThenBy(l => l.Rect.Left).ToList();

        // Union-find: łączymy linie, które wyglądają na ten sam akapit.
        var parent = Enumerable.Range(0, lines.Count).ToArray();
        int Find(int i) => parent[i] == i ? i : parent[i] = Find(parent[i]);
        void Union(int a, int b) => parent[Find(a)] = Find(b);

        for (int i = 0; i < lines.Count; i++)
        {
            for (int j = i + 1; j < lines.Count; j++)
            {
                var a = lines[i];
                var b = lines[j];
                double h = Math.Max(a.Height, b.Height);
                double hMin = Math.Min(a.Height, b.Height);
                if (b.Rect.Top - a.Rect.Bottom > 1.2 * h) break; // dalej już tylko niższe linie
                if (hMin < 0.7 * h) continue; // inna wielkość czcionki (np. nagłówek)

                double vOverlap = Math.Min(a.Rect.Bottom, b.Rect.Bottom) - Math.Max(a.Rect.Top, b.Rect.Top);
                if (vOverlap > 0.5 * hMin)
                {
                    // Ten sam wiersz, OCR rozdzielił go na kawałki — połącz, jeśli przerwa jest mała.
                    double hGap = Math.Max(a.Rect.Left, b.Rect.Left) - Math.Min(a.Rect.Right, b.Rect.Right);
                    if (hGap < 1.5 * h) Union(i, j);
                    continue;
                }

                var (upper, lower) = a.Rect.Top <= b.Rect.Top ? (a, b) : (b, a);
                double gap = lower.Rect.Top - upper.Rect.Bottom;
                if (gap < -0.3 * hMin || gap > 0.85 * h) continue;

                double xOverlap = Math.Min(a.Rect.Right, b.Rect.Right) - Math.Max(a.Rect.Left, b.Rect.Left);
                double narrower = Math.Min(a.Rect.Width, b.Rect.Width);
                bool overlaps = xOverlap > 0.3 * narrower || xOverlap > 3 * h;
                bool leftAligned = Math.Abs(a.Rect.Left - b.Rect.Left) < 1.5 * h && xOverlap > 0;
                if (overlaps || leftAligned) Union(i, j);
            }
        }

        var groups = lines.Select((l, i) => (l, root: Find(i))).GroupBy(x => x.root).Select(g => g.Select(x => x.l).ToList()).ToList();
        var paragraphs = new List<TextParagraph>();
        foreach (var group in groups)
        {
            var p = MakeParagraph(group);
            paragraphs.Add(p);
        }
        paragraphs = paragraphs.OrderBy(p => p.Rect.Top).ThenBy(p => p.Rect.Left).ToList();
        for (int i = 0; i < paragraphs.Count; i++)
            foreach (var row in paragraphs[i].Rows)
                foreach (var line in row)
                    line.Paragraph = i;

        return new TextSnapshot { Region = region, Lines = lines, Paragraphs = paragraphs, Tiles = tiles };
    }

    private static TextParagraph MakeParagraph(List<OcrLineInfo> lines)
    {
        // Wiersze: linie o podobnym środku w pionie.
        var sorted = lines.OrderBy(l => l.Rect.CenterY).ToList();
        var rows = new List<List<OcrLineInfo>>();
        foreach (var line in sorted)
        {
            var last = rows.LastOrDefault();
            if (last is not null && Math.Abs(last[0].Rect.CenterY - line.Rect.CenterY) < 0.5 * Math.Max(last[0].Height, line.Height))
                last.Add(line);
            else
                rows.Add([line]);
        }
        foreach (var row in rows) row.Sort((x, y) => x.Rect.Left.CompareTo(y.Rect.Left));

        var words = new List<OcrWordInfo>();
        var wordRow = new List<int>();
        for (int r = 0; r < rows.Count; r++)
        {
            foreach (var w in rows[r].SelectMany(l => l.Words).OrderBy(w => w.Rect.Left))
            {
                words.Add(w);
                wordRow.Add(r);
            }
        }

        var heights = lines.Select(l => l.Height).OrderBy(h => h).ToList();
        return new TextParagraph
        {
            Rows = rows,
            Words = words,
            WordRow = wordRow,
            Rect = TextParagraph.Union(lines.Select(l => l.Rect)),
            LineHeight = heights[heights.Count / 2],
        };
    }

    // ---------------- Wybór fragmentu pod kursorem ----------------

    public static TextSelection? SelectAt(TextSnapshot s, double x, double y, TextUnit unit, double pad)
    {
        var line = FindLine(s, x, y);
        if (line is null || line.Paragraph < 0) return null;
        var para = s.Paragraphs[line.Paragraph];
        int row = para.Rows.FindIndex(r => r.Contains(line));
        if (row < 0) return null;

        return unit switch
        {
            TextUnit.Line => MakeLine(para, row, pad),
            TextUnit.Paragraph => MakeParagraphSelection(para, pad),
            _ => MakeSentence(para, NearestWordInRow(para, row, x), pad),
        };
    }

    private static OcrLineInfo? FindLine(TextSnapshot s, double x, double y)
    {
        OcrLineInfo? best = null;
        double bestD = double.MaxValue;
        foreach (var l in s.Lines)
        {
            double h = l.Height;
            var r = l.Rect;
            bool near = x >= r.Left - 0.8 * h && x <= r.Right + 0.8 * h && y >= r.Top - 0.45 * h && y <= r.Bottom + 0.45 * h;
            if (!near) continue;
            double d = Distance(r, x, y);
            if (d < bestD)
            {
                bestD = d;
                best = l;
            }
        }
        return best;
    }

    private static int NearestWordInRow(TextParagraph p, int row, double x)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int i = 0; i < p.Words.Count; i++)
        {
            if (p.WordRow[i] != row) continue;
            var r = p.Words[i].Rect;
            double d = x < r.Left ? r.Left - x : x > r.Right ? x - r.Right : 0;
            if (d < bestD)
            {
                bestD = d;
                best = i;
            }
        }
        return Math.Max(best, 0);
    }

    private static TextSelection MakeLine(TextParagraph p, int row, double pad)
    {
        var rect = p.RowRect(row);
        return new TextSelection
        {
            Unit = TextUnit.Line,
            Rects = [Inflate(rect, pad)],
            Bounds = rect,
            LineHeight = p.LineHeight,
            AnchorX = rect.CenterX,
            AnchorY = rect.CenterY,
            Text = string.Join(' ', p.Rows[row].Select(l => l.Text)),
        };
    }

    private static TextSelection MakeParagraphSelection(TextParagraph p, double pad)
    {
        var first = p.RowRect(0);
        return new TextSelection
        {
            Unit = TextUnit.Paragraph,
            Rects = [Inflate(p.Rect, pad)],
            Bounds = p.Rect,
            LineHeight = p.LineHeight,
            AnchorX = first.CenterX,
            AnchorY = first.CenterY,
            Text = string.Join(' ', p.Words.Select(w => w.Text)),
        };
    }

    private static TextSelection MakeSentence(TextParagraph p, int word, double pad)
    {
        var (start, end) = SentenceAround(p.Words, word);

        // Prostokąt dla każdego wiersza zdania.
        var rows = new List<RectD>();
        int currentRow = -1;
        var current = new List<RectD>();
        for (int i = start; i <= end; i++)
        {
            if (p.WordRow[i] != currentRow)
            {
                if (current.Count > 0) rows.Add(TextParagraph.Union(current));
                current.Clear();
                currentRow = p.WordRow[i];
            }
            current.Add(p.Words[i].Rect);
        }
        if (current.Count > 0) rows.Add(TextParagraph.Union(current));

        // Najwyżej 3 prostokąty: pierwszy wiersz, środek, ostatni wiersz.
        if (rows.Count > 3)
            rows = [rows[0], TextParagraph.Union(rows.Skip(1).Take(rows.Count - 2)), rows[^1]];

        // Wypełnij przerwy między wierszami, żeby nie było ciemnych pasków.
        for (int i = 0; i + 1 < rows.Count; i++)
        {
            double gap = rows[i + 1].Top - rows[i].Bottom;
            if (gap > 0 && gap < 1.5 * p.LineHeight)
            {
                double mid = (rows[i].Bottom + rows[i + 1].Top) / 2;
                rows[i] = rows[i] with { Bottom = mid };
                rows[i + 1] = rows[i + 1] with { Top = mid };
            }
        }

        var bounds = TextParagraph.Union(rows);
        var first = p.Words[start].Rect;
        return new TextSelection
        {
            Unit = TextUnit.Sentence,
            Rects = rows.Select(r => Inflate(r, pad)).ToList(),
            Bounds = bounds,
            LineHeight = p.LineHeight,
            AnchorX = first.CenterX,
            AnchorY = first.CenterY,
            Text = string.Join(' ', p.Words.Skip(start).Take(end - start + 1).Select(w => w.Text)),
        };
    }

    public static (int Start, int End) SentenceAround(List<OcrWordInfo> words, int index)
    {
        int s = index;
        while (s > 0 && !EndsSentence(words, s - 1)) s--;
        int e = index;
        while (e < words.Count - 1 && !EndsSentence(words, e)) e++;
        return (s, e);
    }

    public static bool EndsSentence(List<OcrWordInfo> words, int i)
    {
        var t = words[i].Text.TrimEnd('"', '\'', '”', '’', '»', ')', ']', '“', '*');
        if (t.Length == 0) return false;
        char c = t[^1];
        if (c is not ('.' or '!' or '?' or '…')) return false;

        if (c == '.')
        {
            var core = t.TrimEnd('.').TrimStart('(', '"', '„', '«', '“', '[').ToLowerInvariant();
            if (core.Length == 0) return false;
            if (Abbreviations.Contains(core)) return false;
            if (core.Length == 1 && char.IsLetter(core[0])) return false;      // inicjał: "J."
            if (core.All(ch => char.IsDigit(ch) || ch == '.')) return false;   // "1." (wyliczenie), "21.11."
        }

        if (i + 1 < words.Count)
        {
            var next = words[i + 1].Text.TrimStart('"', '„', '«', '(', '“', '\'', '[', '*');
            if (next.Length > 0 && char.IsLower(next[0])) return false;      // po kropce mała litera — to nie koniec zdania
        }
        return true;
    }

    // ---------------- Przechodzenie klawiszami ----------------

    /// <summary>Następny (dir = +1) albo poprzedni (dir = -1) fragment tej samej jednostki. Null, gdy nie ma go na zrzucie.</summary>
    public static TextSelection? Step(TextSnapshot s, TextSelection current, int dir, double pad)
    {
        switch (current.Unit)
        {
            case TextUnit.Line:
            {
                (TextParagraph P, int Row)? best = null;
                double bestD = double.MaxValue;
                foreach (var p in s.Paragraphs)
                {
                    for (int r = 0; r < p.Rows.Count; r++)
                    {
                        var rr = p.RowRect(r);
                        double dy = (rr.CenterY - current.Bounds.CenterY) * dir;
                        if (dy < 0.5 * current.LineHeight || !OverlapsX(rr, current.Bounds)) continue;
                        if (dy < bestD)
                        {
                            bestD = dy;
                            best = (p, r);
                        }
                    }
                }
                return best is { } b ? MakeLine(b.P, b.Row, pad) : null;
            }
            case TextUnit.Paragraph:
            {
                var next = AdjacentParagraph(s, current.Bounds, current.LineHeight, dir);
                return next is null ? null : MakeParagraphSelection(next, pad);
            }
            default:
            {
                // Odnajdź bieżące zdanie na tym zrzucie i przejdź do sąsiedniego.
                var line = FindLine(s, current.AnchorX, current.AnchorY);
                if (line is not null && line.Paragraph >= 0)
                {
                    var p = s.Paragraphs[line.Paragraph];
                    int row = p.Rows.FindIndex(r => r.Contains(line));
                    int word = NearestWordInRow(p, row, current.AnchorX);
                    var (start, end) = SentenceAround(p.Words, word);
                    if (dir > 0 && end + 1 < p.Words.Count) return MakeSentence(p, end + 1, pad);
                    if (dir < 0 && start > 0) return MakeSentence(p, start - 1, pad);
                }

                var next = AdjacentParagraph(s, current.Bounds, current.LineHeight, dir);
                if (next is null) return null;
                return MakeSentence(next, dir > 0 ? 0 : next.Words.Count - 1, pad);
            }
        }
    }

    private static TextParagraph? AdjacentParagraph(TextSnapshot s, RectD bounds, double lineHeight, int dir)
    {
        TextParagraph? best = null;
        double bestD = double.MaxValue;
        foreach (var p in s.Paragraphs)
        {
            if (!OverlapsX(p.Rect, bounds)) continue;
            double d = dir > 0 ? p.Rect.Top - bounds.Bottom : bounds.Top - p.Rect.Bottom;
            if (d < -0.3 * lineHeight) continue; // nie w tym kierunku (albo to ten sam akapit)
            if (d < bestD)
            {
                bestD = d;
                best = p;
            }
        }
        return best;
    }

    // ---------------- Pomocnicze ----------------

    private static bool OverlapsX(RectD a, RectD b) => Math.Min(a.Right, b.Right) > Math.Max(a.Left, b.Left);

    private static RectD Inflate(RectD r, double pad) => new(r.Left - pad, r.Top - pad, r.Right + pad, r.Bottom + pad);

    public static double Distance(RectD r, double x, double y)
    {
        double dx = Math.Max(Math.Max(r.Left - x, 0), x - r.Right);
        double dy = Math.Max(Math.Max(r.Top - y, 0), y - r.Bottom);
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
