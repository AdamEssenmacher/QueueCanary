namespace QueueCanary.Core;

/// User-supplied comparisons. Zero means there is no known reference for that resource.
public sealed record ReferenceLimits(int Macs = 5, int Hosted = 20, int ContributorMacs = 0,
    int ContributorHosted = 0, bool IncludePublic = false)
{
    public bool Valid => Macs > 0 && Hosted > 0 && Macs <= Hosted && Hosted <= 100000 &&
        ContributorMacs is >= 0 and <= 100000 && ContributorHosted is >= 0 and <= 100000 &&
        (ContributorHosted == 0 || ContributorMacs <= ContributorHosted);
}
