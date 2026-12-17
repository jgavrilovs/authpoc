namespace SessionPoc.Tests.Support;

/// <summary>A clock the test moves by hand. Starts at the real time, so Redis TTLs and Data Protection keys stay valid.</summary>
public sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
