using System.Text;
using SharpEngine.Interop;

namespace SharpEngine.UI;

internal readonly record struct UiFontLineMetrics(float LineHeight, float Ascender);

internal readonly record struct UiTextLineSpan(int StartIndex, int Length, float Width);

internal sealed class UiTextLayoutResult
{
    internal required string DisplayText
    {
        get;
        init;
    }
    internal required IReadOnlyList<UiTextLineSpan> Lines
    {
        get;
        init;
    }
    internal float Width
    {
        get;
        init;
    }
    internal float Height
    {
        get;
        init;
    }
    internal float LineHeight
    {
        get;
        init;
    }
    internal float Ascender
    {
        get;
        init;
    }
}

internal sealed class UiFontEngine
{
    internal static UiFontEngine Shared
    {
        get;
    } = new();

    private readonly Dictionary<ulong, NativeUiGlyphMetric> GlyphCache = new();
    private readonly Dictionary<uint, UiFontLineMetrics> LineMetricCache = new();

    private static int ClampSize(float PixelSize)
    {
        if (!float.IsFinite(PixelSize))
        {
            return 14;
        }
        return Math.Clamp((int)MathF.Round(PixelSize), 8, 128);
    }

    private static uint MakeLineKey(UiFontRole Role, int Size)
    {
        return ((uint)Role << 16) | (uint)(Size & 0xFFFF);
    }

    private static ulong MakeGlyphKey(UiFontRole Role, int Size, uint Codepoint)
    {
        return ((ulong)((uint)Role & 0xFu) << 44)
            | ((ulong)((uint)Size & 0xFFFu) << 32)
            | Codepoint;
    }

    internal UiFontLineMetrics GetLineMetrics(UiFontRole Role, float PixelSize)
    {
        var RoundedSize = ClampSize(PixelSize);
        var LineKey = MakeLineKey(Role, RoundedSize);
        UiFontLineMetrics Cached;
        if (LineMetricCache.TryGetValue(LineKey, out Cached))
        {
            return Cached;
        }

        if (NativeUiBridge.HasFontApi)
        {
            Span<uint> ProbeCodepoint = stackalloc uint[1];
            ProbeCodepoint[0] = (uint)' ';
            Span<NativeUiGlyphMetric> ProbeOut = stackalloc NativeUiGlyphMetric[1];
            float LineHeight;
            float Ascender;
            if (NativeUiBridge.TryQueryGlyphs((uint)Role, RoundedSize, ProbeCodepoint, ProbeOut, out LineHeight, out Ascender))
            {
                GlyphCache[MakeGlyphKey(Role, RoundedSize, (uint)' ')] = ProbeOut[0];
                var Result = new UiFontLineMetrics(LineHeight, Ascender);
                LineMetricCache[LineKey] = Result;
                return Result;
            }
        }

        var Synthetic = new UiFontLineMetrics(RoundedSize * 1.3f, RoundedSize * 0.85f);
        LineMetricCache[LineKey] = Synthetic;
        return Synthetic;
    }

    internal void EnsureGlyphs(UiFontRole Role, float PixelSize, string Text)
    {
        if (string.IsNullOrEmpty(Text))
        {
            return;
        }
        var RoundedSize = ClampSize(PixelSize);
        var Missing = new List<uint>();
        var Index = 0;
        while (Index < Text.Length)
        {
            var RuneResult = Rune.DecodeFromUtf16(Text.AsSpan(Index), out var Codepoint, out var Consumed);
            var Value = RuneResult == System.Buffers.OperationStatus.Done ? (uint)Codepoint.Value : (uint)'?';
            Index += Math.Max(1, Consumed);
            if (Value == '\r' || Value == '\n')
            {
                continue;
            }
            var Key = MakeGlyphKey(Role, RoundedSize, Value);
            if (!GlyphCache.ContainsKey(Key) && !Missing.Contains(Value))
            {
                Missing.Add(Value);
            }
        }

        if (Missing.Count == 0)
        {
            return;
        }

        if (NativeUiBridge.HasFontApi)
        {
            var Buffer = new NativeUiGlyphMetric[Missing.Count];
            var Source = Missing.ToArray();
            float LineHeight;
            float Ascender;
            if (NativeUiBridge.TryQueryGlyphs((uint)Role, RoundedSize, Source, Buffer, out LineHeight, out Ascender))
            {
                LineMetricCache[MakeLineKey(Role, RoundedSize)] = new UiFontLineMetrics(LineHeight, Ascender);
                for (var I = 0; I < Missing.Count; I++)
                {
                    GlyphCache[MakeGlyphKey(Role, RoundedSize, Missing[I])] = Buffer[I];
                }
                return;
            }
        }

        for (var I = 0; I < Missing.Count; I++)
        {
            var Codepoint = Missing[I];
            GlyphCache[MakeGlyphKey(Role, RoundedSize, Codepoint)] = BuildSyntheticGlyph(Codepoint, RoundedSize);
        }
    }

    internal NativeUiGlyphMetric GetGlyph(UiFontRole Role, float PixelSize, uint Codepoint)
    {
        var RoundedSize = ClampSize(PixelSize);
        var Key = MakeGlyphKey(Role, RoundedSize, Codepoint);
        NativeUiGlyphMetric Cached;
        if (GlyphCache.TryGetValue(Key, out Cached))
        {
            return Cached;
        }

        if (NativeUiBridge.HasFontApi)
        {
            Span<uint> Codes = stackalloc uint[1];
            Codes[0] = Codepoint;
            Span<NativeUiGlyphMetric> Metrics = stackalloc NativeUiGlyphMetric[1];
            float LineHeight;
            float Ascender;
            if (NativeUiBridge.TryQueryGlyphs((uint)Role, RoundedSize, Codes, Metrics, out LineHeight, out Ascender))
            {
                LineMetricCache[MakeLineKey(Role, RoundedSize)] = new UiFontLineMetrics(LineHeight, Ascender);
                GlyphCache[Key] = Metrics[0];
                return Metrics[0];
            }
        }

        var Fallback = BuildSyntheticGlyph(Codepoint, RoundedSize);
        GlyphCache[Key] = Fallback;
        return Fallback;
    }

    internal UiSize MeasureText(
        string Text,
        UiFontRole Role,
        float PixelSize,
        float MaxWidth = 0.0f,
        UiTextOverflow Overflow = UiTextOverflow.Clip)
    {
        var Layout = LayoutText(Text, Role, PixelSize, MaxWidth, Overflow);
        return new UiSize(Layout.Width, Layout.Height);
    }

    internal UiTextLayoutResult LayoutText(
        string Text,
        UiFontRole Role,
        float PixelSize,
        float MaxWidth,
        UiTextOverflow Overflow)
    {
        var LineMetrics = GetLineMetrics(Role, PixelSize);
        if (string.IsNullOrEmpty(Text))
        {
            return new UiTextLayoutResult
            {
                DisplayText = string.Empty,
                Lines = [],
                Width = 0.0f,
                Height = LineMetrics.LineHeight,
                LineHeight = LineMetrics.LineHeight,
                Ascender = LineMetrics.Ascender,
            };
        }

        EnsureGlyphs(Role, PixelSize, Text);

        if (Overflow == UiTextOverflow.Ellipsis && MaxWidth > 0.0f && !Text.Contains('\n'))
        {
            var FullWidth = MeasureSingleLine(Text, Role, PixelSize);
            if (FullWidth > MaxWidth)
            {
                var Truncated = TruncateToWidth(Text, Role, PixelSize, MaxWidth, out var TruncatedWidth);
                return new UiTextLayoutResult
                {
                    DisplayText = Truncated,
                    Lines = [new UiTextLineSpan(0, Truncated.Length, TruncatedWidth)],
                    Width = TruncatedWidth,
                    Height = LineMetrics.LineHeight,
                    LineHeight = LineMetrics.LineHeight,
                    Ascender = LineMetrics.Ascender,
                };
            }
        }

        var Lines = new List<UiTextLineSpan>();
        var Pos = 0;
        var MaxLineWidth = 0.0f;
        var AllowWrap = Overflow == UiTextOverflow.Wrap && MaxWidth > 0.0f;

        while (Pos <= Text.Length)
        {
            var NewlinePos = Text.IndexOf('\n', Pos);
            var SegmentEnd = NewlinePos >= 0 ? NewlinePos : Text.Length;
            var SegmentStart = Pos;
            var CleanEnd = SegmentEnd;
            if (CleanEnd > SegmentStart && Text[CleanEnd - 1] == '\r')
            {
                CleanEnd--;
            }

            if (!AllowWrap || CleanEnd == SegmentStart)
            {
                var LineWidth = MeasureSlice(Text, SegmentStart, CleanEnd - SegmentStart, Role, PixelSize);
                Lines.Add(new UiTextLineSpan(SegmentStart, CleanEnd - SegmentStart, LineWidth));
                if (LineWidth > MaxLineWidth)
                {
                    MaxLineWidth = LineWidth;
                }
            }
            else
            {
                WrapSegment(Text, SegmentStart, CleanEnd, Role, PixelSize, MaxWidth, Lines, ref MaxLineWidth);
            }

            if (NewlinePos < 0)
            {
                break;
            }
            Pos = NewlinePos + 1;
            if (Pos == Text.Length)
            {
                Lines.Add(new UiTextLineSpan(Pos, 0, 0.0f));
                break;
            }
        }

        return new UiTextLayoutResult
        {
            DisplayText = Text,
            Lines = Lines,
            Width = MaxLineWidth,
            Height = MathF.Max(1, Lines.Count) * LineMetrics.LineHeight,
            LineHeight = LineMetrics.LineHeight,
            Ascender = LineMetrics.Ascender,
        };
    }

    internal float MeasureSingleLine(string Text, UiFontRole Role, float PixelSize)
    {
        return MeasureSlice(Text, 0, Text.Length, Role, PixelSize);
    }

    internal float MeasureCaretOffset(string Text, UiFontRole Role, float PixelSize, int CaretIndex)
    {
        if (string.IsNullOrEmpty(Text) || CaretIndex <= 0)
        {
            return 0.0f;
        }
        var Clamped = Math.Clamp(CaretIndex, 0, Text.Length);
        return MeasureSlice(Text, 0, Clamped, Role, PixelSize);
    }

    internal int HitTestCaretIndex(string Text, UiFontRole Role, float PixelSize, float LocalX)
    {
        if (string.IsNullOrEmpty(Text) || LocalX <= 0.0f)
        {
            return 0;
        }
        EnsureGlyphs(Role, PixelSize, Text);
        var CursorX = 0.0f;
        var Index = 0;
        while (Index < Text.Length)
        {
            var Status = Rune.DecodeFromUtf16(Text.AsSpan(Index), out var Codepoint, out var Consumed);
            var Advance = GetGlyph(Role, PixelSize, Status == System.Buffers.OperationStatus.Done ? (uint)Codepoint.Value : (uint)'?').AdvanceX;
            var Midpoint = CursorX + Advance * 0.5f;
            if (LocalX < Midpoint)
            {
                return Index;
            }
            CursorX += Advance;
            Index += Math.Max(1, Consumed);
        }
        return Text.Length;
    }

    private float MeasureSlice(string Text, int Start, int Length, UiFontRole Role, float PixelSize)
    {
        if (Length <= 0)
        {
            return 0.0f;
        }
        EnsureGlyphs(Role, PixelSize, Text.Substring(Start, Length));
        var Width = 0.0f;
        var End = Start + Length;
        var Index = Start;
        while (Index < End)
        {
            var Status = Rune.DecodeFromUtf16(Text.AsSpan(Index, End - Index), out var Codepoint, out var Consumed);
            var Metric = GetGlyph(Role, PixelSize, Status == System.Buffers.OperationStatus.Done ? (uint)Codepoint.Value : (uint)'?');
            Width += Metric.AdvanceX;
            Index += Math.Max(1, Consumed);
        }
        return Width;
    }

    private string TruncateToWidth(string Text, UiFontRole Role, float PixelSize, float MaxWidth, out float ResultWidth)
    {
        const string Ellipsis = "...";
        EnsureGlyphs(Role, PixelSize, Ellipsis);
        var EllipsisWidth = MeasureSlice(Ellipsis, 0, Ellipsis.Length, Role, PixelSize);
        if (EllipsisWidth >= MaxWidth)
        {
            ResultWidth = EllipsisWidth;
            return Ellipsis;
        }

        var Budget = MaxWidth - EllipsisWidth;
        var Accum = 0.0f;
        var KeepEnd = 0;
        var Index = 0;
        while (Index < Text.Length)
        {
            var Status = Rune.DecodeFromUtf16(Text.AsSpan(Index), out var Codepoint, out var Consumed);
            var Step = Math.Max(1, Consumed);
            var Advance = GetGlyph(Role, PixelSize, Status == System.Buffers.OperationStatus.Done ? (uint)Codepoint.Value : (uint)'?').AdvanceX;
            if (Accum + Advance > Budget)
            {
                break;
            }
            Accum += Advance;
            KeepEnd = Index + Step;
            Index += Step;
        }
        ResultWidth = Accum + EllipsisWidth;
        return Text[..KeepEnd] + Ellipsis;
    }

    private void WrapSegment(
        string Text,
        int Start,
        int End,
        UiFontRole Role,
        float PixelSize,
        float MaxWidth,
        List<UiTextLineSpan> Output,
        ref float MaxLineWidth)
    {
        var LineStart = Start;
        var Cursor = Start;
        var LineWidth = 0.0f;
        var LastBreakIndex = -1;
        var WidthAtBreak = 0.0f;

        while (Cursor < End)
        {
            var Status = Rune.DecodeFromUtf16(Text.AsSpan(Cursor, End - Cursor), out var Codepoint, out var Consumed);
            var Step = Math.Max(1, Consumed);
            var Value = Status == System.Buffers.OperationStatus.Done ? (uint)Codepoint.Value : (uint)'?';
            var Advance = GetGlyph(Role, PixelSize, Value).AdvanceX;
            var NextWidth = LineWidth + Advance;

            if (NextWidth > MaxWidth && Cursor > LineStart)
            {
                if (LastBreakIndex > LineStart)
                {
                    Output.Add(new UiTextLineSpan(LineStart, LastBreakIndex - LineStart, WidthAtBreak));
                    if (WidthAtBreak > MaxLineWidth)
                    {
                        MaxLineWidth = WidthAtBreak;
                    }
                    LineStart = LastBreakIndex;
                    while (LineStart < End && Text[LineStart] == ' ')
                    {
                        LineStart++;
                    }
                    Cursor = LineStart;
                    LineWidth = 0.0f;
                    LastBreakIndex = -1;
                    continue;
                }

                Output.Add(new UiTextLineSpan(LineStart, Cursor - LineStart, LineWidth));
                if (LineWidth > MaxLineWidth)
                {
                    MaxLineWidth = LineWidth;
                }
                LineStart = Cursor;
                LineWidth = 0.0f;
                LastBreakIndex = -1;
                continue;
            }

            LineWidth = NextWidth;
            Cursor += Step;
            if (Value == ' ' || Value == '\t')
            {
                LastBreakIndex = Cursor;
                WidthAtBreak = LineWidth - Advance;
            }
        }

        if (LineStart < End || Output.Count == 0)
        {
            Output.Add(new UiTextLineSpan(LineStart, End - LineStart, LineWidth));
            if (LineWidth > MaxLineWidth)
            {
                MaxLineWidth = LineWidth;
            }
        }
    }

    private static NativeUiGlyphMetric BuildSyntheticGlyph(uint Codepoint, int PixelSize)
    {
        var IsWide = Codepoint >= 0x2E80u;
        var Advance = IsWide ? PixelSize * 1.0f : PixelSize * 0.55f;
        return new NativeUiGlyphMetric
        {
            Codepoint = Codepoint,
            AdvanceX = Advance,
            BearingX = 0.0f,
            BearingY = PixelSize * 0.8f,
            Width = Advance * 0.8f,
            Height = PixelSize * 0.8f,
            U0 = 0.0f,
            V0 = 0.0f,
            U1 = 0.0f,
            V1 = 0.0f,
        };
    }
}
