using NUnit.Framework;

/// <summary>
/// 验证 ReferenceCollectorData 排序比较器的序数字符串比较行为。
/// </summary>
public class ReferenceCollectorDataComparerTests
{
    private readonly ReferenceCollectorDataComparer comparer = new ReferenceCollectorDataComparer();

    /// <summary>
    /// 验证较小和较大键的比较结果符号。
    /// </summary>
    [Test]
    public void OrdinalComparisonOrdersKeysByUnsignedCodeUnit()
    {
        ReferenceCollectorData alpha = new ReferenceCollectorData { key = "alpha" };
        ReferenceCollectorData beta = new ReferenceCollectorData { key = "beta" };

        Assert.Less(comparer.Compare(alpha, beta), 0);
        Assert.Greater(comparer.Compare(beta, alpha), 0);
    }

    /// <summary>
    /// 验证相同键产生相等结果。
    /// </summary>
    [Test]
    public void OrdinalComparisonTreatsEqualKeysAsEqual()
    {
        ReferenceCollectorData alpha = new ReferenceCollectorData { key = "alpha" };
        ReferenceCollectorData duplicate = new ReferenceCollectorData { key = "alpha" };

        Assert.That(comparer.Compare(alpha, duplicate), Is.EqualTo(0));
    }

    /// <summary>
    /// 验证序数比较区分大小写。
    /// </summary>
    [Test]
    public void OrdinalComparisonIsCaseSensitive()
    {
        ReferenceCollectorData lower = new ReferenceCollectorData { key = "alpha" };
        ReferenceCollectorData upper = new ReferenceCollectorData { key = "Alpha" };

        Assert.Greater(comparer.Compare(lower, upper), 0);
        Assert.Less(comparer.Compare(upper, lower), 0);
    }

    /// <summary>
    /// 验证空键和普通键的比较及相等行为。
    /// </summary>
    [Test]
    public void OrdinalComparisonSupportsEmptyKeys()
    {
        ReferenceCollectorData empty = new ReferenceCollectorData { key = "" };
        ReferenceCollectorData alpha = new ReferenceCollectorData { key = "alpha" };

        Assert.Less(comparer.Compare(empty, alpha), 0);
        Assert.That(comparer.Compare(empty, empty), Is.EqualTo(0));
    }
}
