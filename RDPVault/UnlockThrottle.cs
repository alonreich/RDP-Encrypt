namespace RDPVault;

public sealed class UnlockThrottle
{
    public static double DelaySeconds(int failures) => failures < 5 ? 0 : Math.Min(60, Math.Pow(2, Math.Min(failures - 4, 6)));

    public TimeSpan Remaining(VaultFile file) => SecurityEnforcer.CooldownRemaining(file);

    public FailureOutcome Record(VaultFile file, string path) => SecurityEnforcer.RecordFailure(file, path);

    public string? BlockedReason(VaultFile file, string path) => SecurityEnforcer.AttemptBlockedReason(file, path);

    public void Clear(VaultFile file, string path) => SecurityEnforcer.ClearFailures(file, path);
}
