using Microsoft.AspNetCore.Mvc;

namespace HemFoundation.Controllers
{
    /// <summary>
    /// Congratulations and Inventory are now separate portals with their own database and logins.
    /// Old links and menus (/Congratulations, /Inventory/...) open the new portal when its address is
    /// set in appsettings (MovedModules:CongratulationsUrl / MovedModules:InventoryUrl); otherwise a
    /// short message is shown.
    /// </summary>
    public class MovedModulesController : Controller
    {
        private readonly IConfiguration _config;
        public MovedModulesController(IConfiguration config) => _config = config;

        [HttpGet("Congratulations")]
        [HttpGet("Congratulations/{*rest}")]
        public IActionResult Congratulations() => Open("Congratulations", _config["MovedModules:CongratulationsUrl"]);

        [HttpGet("Inventory")]
        [HttpGet("Inventory/{*rest}")]
        public IActionResult Inventory() => Open("Inventory Management", _config["MovedModules:InventoryUrl"]);

        private IActionResult Open(string name, string? url)
        {
            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                return Redirect(uri.ToString());

            ViewData["Title"] = name;
            return Content($"{name} is now a separate portal with its own login. Please ask the admin for its address.", "text/plain; charset=utf-8");
        }
    }
}
