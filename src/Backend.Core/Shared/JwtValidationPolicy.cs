namespace Backend.Shared;

public static class JwtValidationPolicy
{
    public static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(1);
}
