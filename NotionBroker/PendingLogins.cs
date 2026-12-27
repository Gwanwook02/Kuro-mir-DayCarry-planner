using System.Security.Cryptography;
using System.Text;

// 한 프로세스 안에서만 유지한다. 잠금 안에서 콜백, 브라우저 확인, 코드 수령을 각각 한 번으로 제한한다.
internal sealed class PendingLogins(TimeProvider clock)
{
    private sealed class Login(byte[] challenge, DateTimeOffset deadline)
    {
        public byte[] Challenge { get; } = challenge;
        public DateTimeOffset Deadline { get; } = deadline;
        public string? Code { get; set; }
        public string? Confirmation { get; set; }
        public bool Denied { get; set; }
        public DateTimeOffset? LastPoll { get; set; }
    }

    private readonly Dictionary<string, Login> _logins = new(StringComparer.Ordinal);

    public static bool IsKey(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public string? Start(string challenge)
    {
        lock (_logins)
        {
            if (_logins.Count >= 512) return null;
            var state = NewKey();
            _logins.Add(state, new Login(Convert.FromHexString(challenge), clock.GetUtcNow().AddMinutes(5)));
            return state;
        }
    }

    // 거절되면 코드가 없으며 브라우저 확인도 필요 없다.
    public bool Callback(string state, string? code, out string? confirmation)
    {
        lock (_logins)
        {
            confirmation = null;
            var login = Find(state);
            if (login is null || login.Denied || login.Code is not null) return false;
            login.Denied = code is null;
            login.Code = code;
            if (code is not null) login.Confirmation = confirmation = NewKey();
            return true;
        }
    }

    public bool Confirm(string state, string confirmation, bool allow)
    {
        lock (_logins)
        {
            var login = Find(state);
            if (login?.Confirmation is null || login.Confirmation != confirmation) return false;
            login.Confirmation = null;
            login.Denied = !allow;
            if (!allow) login.Code = null;
            return true;
        }
    }

    public int Claim(string state, string verifier, out string? code)
    {
        code = null;
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(verifier));
        lock (_logins)
        {
            var login = Find(state);
            if (login is null || !CryptographicOperations.FixedTimeEquals(login.Challenge, hash))
                return StatusCodes.Status410Gone;
            if (!login.Denied && (login.Code is null || login.Confirmation is not null))
            {
                var now = clock.GetUtcNow();
                if (login.LastPoll is { } last && now - last < TimeSpan.FromSeconds(1))
                    return StatusCodes.Status429TooManyRequests;
                login.LastPoll = now;
                return StatusCodes.Status202Accepted;
            }

            _logins.Remove(state);
            code = login.Code;
            return login.Denied ? StatusCodes.Status403Forbidden : StatusCodes.Status200OK;
        }
    }

    private Login? Find(string state) =>
        _logins.TryGetValue(state, out var login) && login.Deadline > clock.GetUtcNow() ? login : null;

    public void RemoveExpired()
    {
        lock (_logins)
        {
            var now = clock.GetUtcNow();
            foreach (var (state, login) in _logins)
                if (login.Deadline <= now) _logins.Remove(state);
        }
    }
}
