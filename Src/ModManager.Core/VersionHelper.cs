namespace ModManager.Core;

/// <summary>
/// 版本比较，逐段按整数比，算法与 Python 版 sdmods.py 的 version_tuple / version_cmp 一致：
/// 按 <c>. - +</c> 分段，每段取开头的连续数字（没有数字按 0），长度不齐补 0。
/// </summary>
internal static class VersionHelper
{
    public static int Compare(string? left, string? right)
    {
        var a = ToTuple(left);
        var b = ToTuple(right);
        var length = Math.Max(a.Count, b.Count);
        for (var i = 0; i < length; i++)
        {
            var x = i < a.Count ? a[i] : 0;
            var y = i < b.Count ? b[i] : 0;
            if (x < y)
            {
                return -1;
            }

            if (x > y)
            {
                return 1;
            }
        }

        return 0;
    }

    private static List<int> ToTuple(string? value)
    {
        var result = new List<int>();
        if (string.IsNullOrWhiteSpace(value))
        {
            result.Add(0);
            return result;
        }

        foreach (var part in value.Split(new[] { '.', '-', '+' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var index = 0;
            while (index < part.Length && char.IsDigit(part[index]))
            {
                index++;
            }

            if (index == 0)
            {
                result.Add(0);
                continue;
            }

            // 数字段可能长到溢出 int，截断处理即可（真实版本号不会这么长）
            result.Add(int.TryParse(part.AsSpan(0, index), out var number) ? number : int.MaxValue);
        }

        if (result.Count == 0)
        {
            result.Add(0);
        }

        return result;
    }
}
