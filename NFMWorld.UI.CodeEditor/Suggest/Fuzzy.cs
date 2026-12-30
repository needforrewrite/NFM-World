using System.Text;

namespace NFMWorld.Reactor.CodeEditing;

/// <summary>A fuzzy match: its score (higher is better) and the matched ranges in the word.</summary>
public sealed class FuzzyScore : IEquatable<FuzzyScore>
{
    /// <summary>No matches and a score of -100, out of the range real matches get.</summary>
    public const int DefaultScoreValue = -100;

    public int Score { get; }
    public IReadOnlyList<OffsetRange> Matches { get; }

    public FuzzyScore(int score, IReadOnlyList<OffsetRange>? matches = null)
    {
        Score = score;
        Matches = matches ?? Array.Empty<OffsetRange>();
    }

    /// <summary>A score of <see cref="DefaultScoreValue"/> with no matches.</summary>
    public static FuzzyScore DefaultScore() => new(DefaultScoreValue);

    public bool IsDefault => Score == DefaultScoreValue && Matches.Count == 0;

    public bool Equals(FuzzyScore? other)
    {
        if (other is null)
            return false;
        if (Score != other.Score || Matches.Count != other.Matches.Count)
            return false;

        for (var i = 0; i < Matches.Count; i++)
        {
            if (Matches[i] != other.Matches[i])
                return false;
        }

        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as FuzzyScore);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Score);
        foreach (var match in Matches)
            hash.Add(match);

        return hash.ToHashCode();
    }
}

/// <summary>Options for fuzzy scoring.</summary>
public readonly record struct FuzzyScoreOptions(bool FirstMatchCanBeWeak, bool BoostFullMatch)
{
    /// <summary>Monaco's <c>FuzzyScoreOptions.default</c>.</summary>
    public static FuzzyScoreOptions MonacoDefault => new(false, true);
}

/// <summary>A string as UTF-16 code units together with its lower-cased form.</summary>
internal sealed class Utf16Text
{
    public int[] Units { get; }
    public int[] Low { get; }
    public int Length => Units.Length;

    public Utf16Text(string text)
    {
        var units = new List<int>(text.Length);
        var low = new List<int>(text.Length);
        Span<char> buffer = stackalloc char[2];

        foreach (var rune in text.EnumerateRunes())
        {
            var original = rune.EncodeToUtf16(buffer);
            for (var i = 0; i < original; i++)
                units.Add(buffer[i]);
            var lowerText = rune.ToString().ToLowerInvariant();

            if (lowerText.Length == original
                && Rune.TryGetRuneAt(lowerText, 0, out var lowerRune)
                && lowerRune.Utf16SequenceLength == lowerText.Length)
            {
                var lowered = lowerRune.EncodeToUtf16(buffer);
                for (var i = 0; i < lowered; i++)
                    low.Add(buffer[i]);
            }
            else
            {
                for (var i = 0; i < original; i++)
                    low.Add(units[units.Count - original + i]);
            }
        }

        Units = units.ToArray();
        Low = low.ToArray();
    }

    public Utf16Text(int[] units, int[] low)
    {
        Units = units;
        Low = low;
    }

    public Utf16Text Slice(int start) =>
        new(Units[start..], Low[start..]);

    public bool SameLowAs(Utf16Text other) => Low.AsSpan().SequenceEqual(other.Low);
}

/// <summary>Fuzzy scoring, ported from Monaco's <c>filters.ts</c>.</summary>
public static class Fuzzy
{
    private const int MaxLen = 128;

    /// <summary>Monaco <c>fuzzyScore</c>.</summary>
    public static FuzzyScore? FuzzyScore(string pattern, string word, FuzzyScoreOptions options) =>
        FuzzyScoreAt(pattern, 0, word, 0, options);

    /// <summary><c>fuzzyScore</c> starting at positions in the pattern and word.</summary>
    public static FuzzyScore? FuzzyScoreAt(
        string pattern,
        int patternPos,
        string word,
        int wordPos,
        FuzzyScoreOptions options
    ) =>
        ScoreUtf16(new Utf16Text(pattern), patternPos, new Utf16Text(word), wordPos, options);

    /// <summary><c>fuzzyScoreGraceful</c>: tries swapped neighbouring characters when there is no match.</summary>
    public static FuzzyScore? FuzzyScoreGraceful(string pattern, string word, FuzzyScoreOptions options) =>
        FuzzyScoreGracefulAt(pattern, 0, word, 0, options);

    public static FuzzyScore? FuzzyScoreGracefulAt(
        string pattern,
        int patternPos,
        string word,
        int wordPos,
        FuzzyScoreOptions options
    ) =>
        ScoreGracefulUtf16(new Utf16Text(pattern), patternPos, new Utf16Text(word), wordPos, options);

    /// <summary><c>fuzzyScoreGracefulAggressive</c>: always tries the swapped permutations and keeps the best.</summary>
    public static FuzzyScore? FuzzyScoreGracefulAggressive(string pattern, string word, FuzzyScoreOptions options) =>
        FuzzyScoreGracefulAggressiveAt(pattern, 0, word, 0, options);

    public static FuzzyScore? FuzzyScoreGracefulAggressiveAt(
        string pattern,
        int patternPos,
        string word,
        int wordPos,
        FuzzyScoreOptions options
    ) =>
        ScoreGracefulAggressiveUtf16(new Utf16Text(pattern), patternPos, new Utf16Text(word), wordPos, options);

    /// <summary>
    /// Monaco <c>anyScore</c>: the first match of the pattern (or a suffix of it, dropping up
    /// to 13 leading characters) in the word; zero score when nothing matches.
    /// </summary>
    public static FuzzyScore AnyScore(string pattern, int patternPos, string word, int wordPos) =>
        AnyScoreUtf16(new Utf16Text(pattern), patternPos, new Utf16Text(word), wordPos);

    internal static FuzzyScore AnyScoreUtf16(Utf16Text pattern, int patternPos, Utf16Text word, int wordPos)
    {
        var max = Math.Min(pattern.Length, 13);
        var options = new FuzzyScoreOptions(true, true);

        while (patternPos < max)
        {
            if (ScoreUtf16(pattern, patternPos, word, wordPos, options) is { } result)
                return result;
            patternPos++;
        }

        return new FuzzyScore(0);
    }

    internal static FuzzyScore? ScoreGracefulUtf16(
        Utf16Text pattern,
        int patternPos,
        Utf16Text word,
        int wordPos,
        FuzzyScoreOptions options
    ) =>
        ScoreWithPermutations(pattern, patternPos, word, wordPos, false, options);

    internal static FuzzyScore? ScoreGracefulAggressiveUtf16(
        Utf16Text pattern,
        int patternPos,
        Utf16Text word,
        int wordPos,
        FuzzyScoreOptions options
    ) =>
        ScoreWithPermutations(pattern, patternPos, word, wordPos, true, options);

    private static FuzzyScore? ScoreWithPermutations(
        Utf16Text pattern,
        int patternPos,
        Utf16Text word,
        int wordPos,
        bool aggressive,
        FuzzyScoreOptions options
    )
    {
        var top = ScoreUtf16(pattern, patternPos, word, wordPos, options);

        if (top is not null && !aggressive)
            return top;

        if (pattern.Length >= 3)
        {
            var tries = Math.Min(7, pattern.Length - 1);

            for (var moving = patternPos + 1; moving < tries; moving++)
            {
                if (NextTypoPermutation(pattern, moving) is not { } permuted)
                    continue;

                if (ScoreUtf16(permuted, patternPos, word, wordPos, options) is { } candidate)
                {
                    candidate = new FuzzyScore(candidate.Score - 3, candidate.Matches);
                    if (top is null || candidate.Score > top.Score)
                        top = candidate;
                }
            }
        }

        return top;
    }

    private static Utf16Text? NextTypoPermutation(Utf16Text pattern, int pos)
    {
        if (pos + 1 >= pattern.Length)
            return null;
        var a = pattern.Units[pos];
        var b = pattern.Units[pos + 1];

        if (a == b)
            return null;
        var units = (int[])pattern.Units.Clone();
        units[pos] = b;
        units[pos + 1] = a;
        var low = (int[])pattern.Low.Clone();
        low[pos] = pattern.Low[pos + 1];
        low[pos + 1] = pattern.Low[pos];

        return new Utf16Text(units, low);
    }

    private enum Arrow
    {
        None,
        Diag,
        Left,
        LeftLeft,
    }

    private sealed class Table<T> where T : struct
    {
        private readonly int _cols;
        private readonly T[] _cells;

        public Table(int rows, int cols, T fill)
        {
            _cols = cols;
            _cells = new T[rows * cols];
            Array.Fill(_cells, fill);
        }

        public T Get(int row, int col) => _cells[row * _cols + col];

        public void Set(int row, int col, T value) => _cells[row * _cols + col] = value;
    }

    /// <summary>Monaco <c>isPatternInWord</c>.</summary>
    private static bool IsPatternInWord(
        int[] patternLow,
        int patternPos,
        int patternLen,
        int[] wordLow,
        int wordPos,
        int wordLen,
        int[]? minWordMatchPos
    )
    {
        while (patternPos < patternLen && wordPos < wordLen)
        {
            if (patternLow[patternPos] == wordLow[wordPos])
            {
                if (minWordMatchPos is not null)
                    minWordMatchPos[patternPos] = wordPos;
                patternPos++;
            }

            wordPos++;
        }

        return patternPos == patternLen;
    }

    /// <summary>Monaco <c>fuzzyScore</c> on UTF-16 text.</summary>
    internal static FuzzyScore? ScoreUtf16(
        Utf16Text pattern,
        int patternStart,
        Utf16Text word,
        int wordStart,
        FuzzyScoreOptions options
    )
    {
        var patternLen = Math.Min(pattern.Length, MaxLen);
        var wordLen = Math.Min(word.Length, MaxLen);

        if (patternStart >= patternLen
            || wordStart >= wordLen
            || patternLen - patternStart > wordLen - wordStart)
            return null;

        var patternLow = pattern.Low;
        var wordLow = word.Low;
        var minWordMatchPos = new int[patternLen];

        if (!IsPatternInWord(patternLow, patternStart, patternLen, wordLow, wordStart, wordLen, minWordMatchPos))
            return null;

        var maxWordMatchPos = new int[patternLen];
        {
            var patternPos = patternLen - 1;
            var wordPos = wordLen - 1;

            while (patternPos >= patternStart && wordPos >= wordStart)
            {
                if (patternLow[patternPos] == wordLow[wordPos])
                {
                    maxWordMatchPos[patternPos] = wordPos;
                    patternPos--;
                }

                wordPos--;
            }
        }

        var rows = patternLen - patternStart + 1;
        var cols = wordLen - wordStart + 1;
        var table = new Table<int>(rows, cols, 0);
        var diag = new Table<int>(rows, cols, 0);
        var arrows = new Table<Arrow>(rows, cols, Arrow.None);
        var hasStrongFirstMatch = false;
        var row = 1;
        var column = 1;

        for (var patternPos = patternStart; patternPos < patternLen; patternPos++)
        {
            var minPos = minWordMatchPos[patternPos];
            var maxPos = maxWordMatchPos[patternPos];
            var nextMaxPos = patternPos + 1 < patternLen ? maxWordMatchPos[patternPos + 1] : wordLen;
            column = minPos - wordStart + 1;

            for (var wordPos = minPos; wordPos < nextMaxPos; wordPos++)
            {
                int? score = null;

                if (wordPos <= maxPos)
                {
                    score = DoScore(
                        pattern,
                        patternPos,
                        patternStart,
                        word,
                        wordPos,
                        wordLen,
                        wordStart,
                        diag.Get(row - 1, column - 1) == 0,
                        ref hasStrongFirstMatch
                    );
                }

                var diagScore = score is { } s ? s + table.Get(row - 1, column - 1) : (int?)null;
                var canComeLeft = wordPos > minPos;
                var leftScore = canComeLeft
                    ? table.Get(row, column - 1) + (diag.Get(row, column - 1) > 0 ? -5 : 0)
                    : 0;
                var canComeLeftLeft = wordPos > minPos + 1 && diag.Get(row, column - 1) > 0;
                var leftLeftScore = canComeLeftLeft
                    ? table.Get(row, column - 2) + (diag.Get(row, column - 2) > 0 ? -5 : 0)
                    : 0;

                if (canComeLeftLeft
                    && (!canComeLeft || leftLeftScore >= leftScore)
                    && (diagScore is null || leftLeftScore >= diagScore))
                {
                    table.Set(row, column, leftLeftScore);
                    arrows.Set(row, column, Arrow.LeftLeft);
                    diag.Set(row, column, 0);
                }
                else if (canComeLeft && (diagScore is null || leftScore >= diagScore))
                {
                    table.Set(row, column, leftScore);
                    arrows.Set(row, column, Arrow.Left);
                    diag.Set(row, column, 0);
                }
                else if (diagScore is { } diagonal)
                {
                    table.Set(row, column, diagonal);
                    arrows.Set(row, column, Arrow.Diag);
                    diag.Set(row, column, diag.Get(row - 1, column - 1) + 1);
                }
                else
                {
                    throw new InvalidOperationException("fuzzy score: no path into cell");
                }

                column++;
            }

            row++;
        }

        if (!hasStrongFirstMatch && !options.FirstMatchCanBeWeak)
            return null;
        row -= 1;
        column -= 1;

        var finalScore = table.Get(row, column);
        var matched = new List<int>(rows);
        var backwardsDiagLength = 0;
        var maxMatchColumn = 0;

        while (row >= 1)
        {
            var diagColumn = column;

            while (true)
            {
                var arrow = arrows.Get(row, diagColumn);

                if (arrow == Arrow.LeftLeft)
                    diagColumn -= 2;
                else if (arrow == Arrow.Left)
                    diagColumn -= 1;
                else
                    break;

                if (diagColumn < 1)
                    break;
            }

            if (backwardsDiagLength > 1
                && patternLow[patternStart + row - 1] == wordLow[wordStart + column - 1]
                && !IsUpperCaseAtPos(diagColumn + wordStart - 1, word)
                && backwardsDiagLength + 1 > diag.Get(row, diagColumn))
            {
                diagColumn = column;
            }

            backwardsDiagLength = diagColumn == column ? backwardsDiagLength + 1 : 1;
            if (maxMatchColumn == 0)
                maxMatchColumn = diagColumn;
            row -= 1;
            column = diagColumn - 1;
            matched.Add(column);
        }

        if (wordLen - wordStart == patternLen && options.BoostFullMatch)
            finalScore += 2;
        finalScore -= maxMatchColumn - patternLen;

        return new FuzzyScore(finalScore, CreateMatches(wordStart, matched));
    }

    /// <summary>Monaco <c>createMatches</c>: matched positions relative to word start, last one first.</summary>
    private static List<OffsetRange> CreateMatches(int wordStart, List<int> matched)
    {
        var result = new List<OffsetRange>();

        for (var i = matched.Count - 1; i >= 0; i--)
        {
            var pos = matched[i] + wordStart;

            if (result.Count > 0 && result[^1].End == pos)
            {
                var last = result[^1];
                result[^1] = new OffsetRange(last.Start, pos + 1);
            }
            else
            {
                result.Add(new OffsetRange(pos, pos + 1));
            }
        }

        return result;
    }

    private static int? DoScore(
        Utf16Text pattern,
        int patternPos,
        int patternStart,
        Utf16Text word,
        int wordPos,
        int wordLen,
        int wordStart,
        bool newMatchStart,
        ref bool firstMatchStrong
    )
    {
        if (pattern.Low[patternPos] != word.Low[wordPos])
            return null;
        var wordLow = word.Low;
        var prev = wordPos - 1;
        var score = 1;
        var isGapLocation = false;

        if (wordPos == patternPos - patternStart)
        {
            // Common prefix.
            score = pattern.Units[patternPos] == word.Units[wordPos] ? 7 : 5;
        }
        else if (IsUpperCaseAtPos(wordPos, word)
                 && (wordPos == 0 || !IsUpperCaseAtPos(wordPos - 1, word)))
        {
            // Hitting upper-case.
            score = pattern.Units[patternPos] == word.Units[wordPos] ? 7 : 5;
            isGapLocation = true;
        }
        else if (IsSeparatorAtPos(wordLow, wordPos)
                 && (wordPos == 0 || !IsSeparatorAtPos(wordLow, prev)))
        {
            // Hitting a separator.
            score = 5;
        }
        else if (IsSeparatorAtPos(wordLow, prev) || IsWhitespaceAtPos(wordLow, prev))
        {
            // Post separator.
            score = 5;
            isGapLocation = true;
        }

        if (score > 1 && patternPos == patternStart)
            firstMatchStrong = true;

        if (!isGapLocation)
        {
            isGapLocation = IsUpperCaseAtPos(wordPos, word)
                            || IsSeparatorAtPos(wordLow, prev)
                            || IsWhitespaceAtPos(wordLow, prev);
        }

        if (patternPos == patternStart)
        {
            if (wordPos > wordStart)
                score -= isGapLocation ? 3 : 5;
        }
        else if (newMatchStart)
        {
            score += isGapLocation ? 2 : 0;
        }
        else
        {
            score += isGapLocation ? 0 : 1;
        }

        if (wordPos + 1 == wordLen)
            score -= isGapLocation ? 3 : 5;

        return score;
    }

    private static bool IsUpperCaseAtPos(int pos, Utf16Text word) => word.Units[pos] != word.Low[pos];

    /// <summary>Monaco <c>isSeparatorAtPos</c> (reads a code point like <c>codePointAt</c>).</summary>
    private static bool IsSeparatorAtPos(int[] value, int index)
    {
        if (index < 0 || index >= value.Length)
            return false;
        var unit = value[index];
        int code;

        if (unit is >= 0xD800 and < 0xDC00)
        {
            code = index + 1 < value.Length
                   && value[index + 1] is >= 0xDC00 and < 0xE000
                ? 0x10000 + ((unit - 0xD800) << 10) + (value[index + 1] - 0xDC00)
                : unit;
        }
        else
        {
            code = unit;
        }

        return code is 0x5F or 0x2D or 0x2E or 0x20 or 0x2F or 0x5C or 0x27 or 0x22
            or 0x3A or 0x24 or 0x3C or 0x3E or 0x28 or 0x29 or 0x5B or 0x5D or 0x7B or 0x7D
               || IsEmojiImprecise(code);
    }

    private static bool IsWhitespaceAtPos(int[] value, int index) =>
        index >= 0 && index < value.Length && value[index] is 0x20 or 0x09;

    /// <summary>Monaco <c>strings.isEmojiImprecise</c>.</summary>
    internal static bool IsEmojiImprecise(int x) =>
        x is >= 0x1F1E6 and <= 0x1F1FF
            or 8986 or 8987 or 9200 or 9203 or 11088 or 11093
        || x is >= 9728 and <= 10175
        || x is >= 127744 and <= 128591
        || x is >= 128640 and <= 128764
        || x is >= 128992 and <= 129008
        || x is >= 129280 and <= 129535
        || x is >= 129648 and <= 129782;
}

/// <summary>A Monaco <c>FuzzyScorer</c>.</summary>
internal delegate FuzzyScore? Scorer(
    Utf16Text pattern,
    int patternPos,
    Utf16Text word,
    int wordPos,
    FuzzyScoreOptions options
);
