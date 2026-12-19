using HemFoundation.Common;
using HemFoundation.Data;
using HemFoundation.Data.Seed;
using HemFoundation.Helpers;
using HemFoundation.Models;
using HemFoundation.Models.Identity;
using HemFoundation.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Rotativa.AspNetCore;
using System.Net;
using System.Net.Mail;
using System.Net.Security;
using System.Text;


DateTime lastSslAlertSentUtc = DateTime.MinValue;
object sslAlertLock = new();
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(
        builder.Configuration.GetConnectionString("DefaultConnection")));
builder.Services.AddHttpClient("InHouseFileStorage", client =>
{
    client.Timeout = TimeSpan.FromMinutes(3);
})
.ConfigurePrimaryHttpMessageHandler(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    return new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) =>
        {
            bool isExpired = cert != null && DateTime.UtcNow > cert.NotAfter.ToUniversalTime();
            bool isExpiringSoon = cert != null && DateTime.UtcNow.AddDays(7) > cert.NotAfter.ToUniversalTime();

            if (sslPolicyErrors != SslPolicyErrors.None || isExpired || isExpiringSoon)
            {
                bool shouldSend = false;
                lock (sslAlertLock)
                {
                    if ((DateTime.UtcNow - lastSslAlertSentUtc).TotalHours >= 6)
                    {
                        lastSslAlertSentUtc = DateTime.UtcNow;
                        shouldSend = true;
                    }
                }

                if (shouldSend)
                {
                    string endpointUrl = config["FileSettings:InHouseUploadUrl"] ?? "In-House File Server";
                    string subject = cert?.Subject ?? "Unknown Certificate";
                    string expiryStr = cert?.NotAfter.ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? "Unknown";
                    string statusText = isExpired ? "EXPIRED" : (isExpiringSoon ? "EXPIRING SOON (< 7 Days)" : sslPolicyErrors.ToString());

                    string? adminEmail = config["FileSettings:AdminAlertEmail"];
                    string? smtpHost = config["SmtpServer"];
                    int smtpPort = config.GetValue<int>("SMTPPort", 587);
                    bool enableSsl = config.GetValue<bool>("SmtpEnableSsl", true);
                    string? smtpUser = config["SMTPUserName"];
                    string? smtpPass = config["SMTPPassword"];
                    string? fromEmail = config["EmailFrom"] ?? smtpUser;

                    if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(smtpHost) && !string.IsNullOrWhiteSpace(fromEmail))
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var mail = new MailMessage(fromEmail, adminEmail)
                                {
                                    Subject = $"[URGENT ACTION REQUIRED] In-House File Server SSL Certificate {statusText}",
                                    IsBodyHtml = true,
                                    Body = $@"
                                        <h2 style='color:#dc2626;'>Urgent SSL Certificate Alert — In-House File Server</h2>
                                        <p>File uploads/downloads are continuing in fail-open mode, but the SSL certificate needs immediate renewal.</p>
                                        <table border='1' cellpadding='8' cellspacing='0' style='border-collapse:collapse;'>
                                            <tr><td><strong>Target URL</strong></td><td>{WebUtility.HtmlEncode(endpointUrl)}</td></tr>
                                            <tr><td><strong>Status</strong></td><td style='color:#dc2626;font-weight:bold;'>{WebUtility.HtmlEncode(statusText)}</td></tr>
                                            <tr><td><strong>Subject</strong></td><td>{WebUtility.HtmlEncode(subject)}</td></tr>
                                            <tr><td><strong>Expiration (UTC)</strong></td><td>{WebUtility.HtmlEncode(expiryStr)}</td></tr>
                                            <tr><td><strong>Policy Errors</strong></td><td>{WebUtility.HtmlEncode(sslPolicyErrors.ToString())}</td></tr>
                                        </table>"
                                };

                                using var smtp = new SmtpClient(smtpHost, smtpPort)
                                {
                                    EnableSsl = enableSsl,
                                    Credentials = !string.IsNullOrWhiteSpace(smtpUser)
                                        ? new NetworkCredential(smtpUser, smtpPass)
                                        : CredentialCache.DefaultNetworkCredentials
                                };

                                await smtp.SendMailAsync(mail);
                            }
                            catch { }
                        });
                    }
                }
            }

            // Fail-open so file operations never break if SSL certificate expires
            return true;
        }
    };
});
//builder.Services.AddScoped<IFileStorageService, InHouseFileStorageService>();


builder.Services.AddScoped<IPasswordMismatchRepository,
    PasswordMismatchRepository>();
builder.Services.AddScoped<ICertificateManager, CertificateManager>();

builder.Services.AddScoped<IPasswordHasher<IdentityUser>,
    PasswordHasher<IdentityUser>>();

builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequireDigit = false;
    options.Password.RequireLowercase = false;
    options.Password.RequireUppercase = false;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequiredLength = 6;
    options.Password.RequiredUniqueChars = 1;
    options.User.RequireUniqueEmail = false;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.AllowedForNewUsers = true;
    options.SignIn.RequireConfirmedEmail = false;
    options.SignIn.RequireConfirmedPhoneNumber = false;
    options.SignIn.RequireConfirmedAccount = false;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();
builder.Services.AddScoped<ExamBAL>();

var jwtSettings = builder.Configuration.GetSection("JwtSettings");



var secretKey = Encoding.UTF8.GetBytes(jwtSettings["Secret"]!);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;

    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,

        ValidIssuer = jwtSettings["Issuer"],
        ValidAudience = jwtSettings["Audience"],

        IssuerSigningKey = new SymmetricSecurityKey(secretKey),

        ClockSkew = TimeSpan.Zero
    };

    options.Events = new JwtBearerEvents
    {
        OnAuthenticationFailed = context =>
        {
            Console.WriteLine("JWT FAILED");
            Console.WriteLine(context.Exception);
            return Task.CompletedTask;
        },

        OnTokenValidated = context =>
        {
            Console.WriteLine("JWT VALID");
            return Task.CompletedTask;
        }
    };
});

builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.IdleTimeout = TimeSpan.FromHours(8);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
});

builder.Services.AddControllersWithViews()
    .AddRazorRuntimeCompilation();


builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddHostedService<AttendanceBackgroundWorker>();
builder.Services.AddTransient<SMSManager>();
builder.Services.AddScoped<IGroupProjectService, GroupProjectService>();
builder.Services.AddScoped<IFileStorageService,
    InHouseFileStorageService>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ExceptionLoggerService>();

// HEM Sampark: business clock, PDF generation, access checks
builder.Services.AddSingleton<HemFoundation.Services.HemSampark.HemSamparkClock>();
builder.Services.AddScoped<HemFoundation.Services.HemSampark.HemSamparkPdfService>();
builder.Services.AddScoped<HemFoundation.Services.HemSampark.HemSamparkAccess>();
builder.Services.AddSingleton<HemFoundation.Services.HemSampark.HemSamparkShare>();
builder.Services.AddScoped<HemFoundation.Services.HemSampark.HemSamparkEngagement>();
builder.Services.AddHostedService<HemFoundation.Services.HemSampark.HemSamparkNotifyWorker>();

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<HemFoundation.Services.Security.CaptchaService>();
builder.Services.AddScoped<HemFoundation.Services.Academic.AcademicService>();
builder.Services.AddScoped<HemFoundation.Services.Parent.ParentService>();
builder.Services.AddScoped<HemFoundation.Services.TeacherMcq.TeacherMcqService>();
builder.Services.AddSingleton<HemFoundation.Services.Notifications.NotificationQueue>();
builder.Services.AddScoped<HemFoundation.Services.Notifications.NotificationService>();
builder.Services.AddHostedService<HemFoundation.Services.Notifications.NotificationWorker>();
builder.Services.AddSingleton<HemFoundation.Services.AdminDashboardCounts>();
builder.Services.AddHostedService<HemFoundation.Services.AdminDashboardWarmup>();
builder.Services.AddScoped<HemFoundation.Services.HemStore.HemStoreBridge>();
builder.Services.AddSingleton<HemFoundation.Services.SingleLogin.SingleLoginService>();
builder.Services.AddSingleton<HemFoundation.Services.SiteSettings.SiteSettingsService>();
// Inventory Management (admin): Data/Scripts/RunOnce_Inventory_2026_12_05.sql
builder.Services.AddSingleton<HemFoundation.Services.Inventory.InventoryService>();
builder.Services.AddSingleton<HemFoundation.Services.Inventory.InventoryReports>();
builder.Services.AddSingleton<HemFoundation.Services.Inventory.InventoryAccess>();
builder.Services.AddSingleton<HemFoundation.Services.Inventory.InventoryFiles>();
// Affiliate incentive: month-wise summaries (batched database access)
builder.Services.AddScoped<HemFoundation.Services.AffiliateIncentive.AffiliateIncentiveService>();
builder.Services.AddAntiforgery(o => o.HeaderName = "RequestVerificationToken");
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(
    options =>
    {
        options.MultipartBodyLengthLimit =
            110L * 1024 * 1024;
    });
var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}
else
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseMiddleware<GlobalExceptionMiddleware>();
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseSession();
// One login at a time: a browser whose login was replaced elsewhere is signed out.
app.UseMiddleware<HemFoundation.Services.SingleLogin.SingleLoginMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

// 6. Routing (MVC & API support)
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapControllers();
EmailManager.Initialize(app.Configuration);
// 7. Seed Admin Data
using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    await IdentitySeeder.SeedAdminAsync(services);
}


var chromiumPath = Path.Combine(
    app.Environment.ContentRootPath,
    "Chromium"
);

if (!Directory.Exists(chromiumPath))
{
    Directory.CreateDirectory(chromiumPath);
}

var browserFetcher = new PuppeteerSharp.BrowserFetcher(
    new PuppeteerSharp.BrowserFetcherOptions
    {
        Path = chromiumPath
    });

var installedBrowser = await browserFetcher.DownloadAsync();

Console.WriteLine(
    $"Chromium downloaded: {installedBrowser.GetExecutablePath()}"
);
RotativaConfiguration.Setup(
    app.Environment.WebRootPath,
    "Rotativa"
);

app.Run();