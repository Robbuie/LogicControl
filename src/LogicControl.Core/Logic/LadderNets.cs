namespace LogicControl.Core.Logic;

/// <summary>
/// Numbers the points of a rung where power can differ: 0 at the left rail, then one after each
/// instruction and each branch in the order they are walked - a branch's legs first, top down, then
/// the point where they join. Test mode scans and <see cref="LadderLayout"/> draws by these numbers.
/// </summary>
public static class LadderNets
{
    public static int CountIn(LadderSeries root)
    {
        ArgumentNullException.ThrowIfNull(root);
        return 1 + Within(root);
    }

    private static int Within(LadderSeries series) =>
        series.Items.Sum(n => 1 + (n is LadderBranch b ? b.Legs.Sum(Within) : 0));
}
