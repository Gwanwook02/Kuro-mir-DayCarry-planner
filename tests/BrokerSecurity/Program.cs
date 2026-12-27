global using Microsoft.AspNetCore.Http;
using System.Security.Cryptography;
using System.Text;

var clock = new TestClock();
var pending = new PendingLogins(clock);
var verifier = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
var challenge = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
var state = pending.Start(challenge)!;
int failures = 0;
void Check(bool condition, string title)
{
    if (!condition) failures++;
    Console.WriteLine((condition ? "PASS " : "FAIL ") + title);
}
int Poll() => pending.Claim(state, verifier, out _);
Check(pending.Claim(state, "wrong", out _) == 410, "Wrong proof cannot claim");
Check(Poll() == 202 && Poll() == 429, "Limit pending polls per verified login");
clock.Now = clock.Now.AddSeconds(2);
Check(Poll() == 202, "Normal polling interval works");
Check(pending.Callback(state, "ok", out var confirmation) && !pending.Callback(state, "again", out _), "Single callback");
Check(Poll() != 200 && !pending.Confirm(state, "wrong", true), "Confirmation required");
Check(pending.Confirm(state, confirmation!, true) && !pending.Confirm(state, confirmation!, true), "Single confirmation");
Check(pending.Claim(state, verifier, out var code) == 200 && code == "ok" && Poll() == 410, "Result available immediately and only once");
state = pending.Start(challenge)!;
Check(pending.Callback(state, null, out _) && Poll() == 403 && Poll() == 410, "Denial is final");
state = pending.Start(challenge)!;
clock.Now = clock.Now.AddMinutes(5);
Check(Poll() == 410 && !pending.Callback(state, "late", out _), "Expired requests cannot complete");
return failures == 0 ? 0 : 1;

sealed class TestClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
    public override DateTimeOffset GetUtcNow() => Now;
}
