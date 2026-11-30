namespace HemFoundation.Services.SingleLogin
{
    /// <summary>
    /// Signs out a browser whose login was replaced by a login on another device:
    /// pages go to the home page with a message, API calls get 401 with code SESSION_REPLACED.
    /// </summary>
    public class SingleLoginMiddleware
    {
        private readonly RequestDelegate _next;
        public SingleLoginMiddleware(RequestDelegate next) => _next = next;

        public const string ReplacedMessage = "You were logged out because this account was logged in on another device.";

        public async Task InvokeAsync(HttpContext ctx, SingleLoginService single)
        {
            var path = ctx.Request.Path;
            bool exempt = path.StartsWithSegments("/api/auth/login") || path.StartsWithSegments("/api/auth/logout")
                          || path.StartsWithSegments("/api/hemstore-bridge");
            if (!exempt)
            {
                string? key = ctx.Session.GetString(SingleLoginService.SessionKeyName);
                string? token = ctx.Session.GetString(SingleLoginService.SessionTokenName);
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(token) && !await single.IsCurrentAsync(key, token))
                {
                    ctx.Session.Clear();
                    ctx.Response.Headers["X-Session-Replaced"] = "1";
                    bool api = path.StartsWithSegments("/api")
                               || ctx.Request.Headers.XRequestedWith == "XMLHttpRequest"
                               || ctx.Request.Headers.Accept.ToString().Contains("application/json");
                    if (api)
                    {
                        ctx.Response.StatusCode = 401;
                        await ctx.Response.WriteAsJsonAsync(new { success = false, code = "SESSION_REPLACED", message = ReplacedMessage });
                        return;
                    }
                    ctx.Response.Redirect("/?signedOut=elsewhere");
                    return;
                }
            }
            await _next(ctx);
        }
    }
}
