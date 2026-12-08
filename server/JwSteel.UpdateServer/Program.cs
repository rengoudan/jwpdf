using System.Security.Cryptography;
using System.Threading.RateLimiting;
using JwSteel.UpdateServer;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var options = builder.Configuration.GetSection("Update").Get<UpdateOptions>() ?? new UpdateOptions();
var paths = new StoragePaths(Path.GetFullPath(options.DataDirectory, builder.Environment.ContentRootPath));
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(paths);
builder.Services.AddDbContext<Db>(o => o.UseSqlite($"Data Source={paths.Database}"));
builder.Services.AddScoped<PackageStore>();
builder.Services.AddSingleton<IPasswordHasher<Admin>, PasswordHasher<Admin>>();

// 登录状态的密钥放在数据目录，重启后不用重新登录
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(paths.Keys)).SetApplicationName("JwSteel.UpdateServer");

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.LoginPath = "/Login";
    o.Cookie.Name = "jwu.auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.ExpireTimeSpan = TimeSpan.FromHours(12);
    o.SlidingExpiration = true;
});
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery();
builder.Services.AddRazorPages(o =>
{
    o.Conventions.AuthorizeFolder("/");
    o.Conventions.AllowAnonymousToPage("/Login");
});

// 放在 Nginx / Caddy 后面时，从转发头取客户端的地址和协议（默认只信任本机的代理）
builder.Services.Configure<ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy(PublicEndpoints.CheckInLimit, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "-",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<Db>();
    db.Database.EnsureCreated();
    db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
    if (!db.Admins.Any())
    {
        bool generated = string.IsNullOrEmpty(options.AdminPassword);
        string password = generated ? Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant() : options.AdminPassword;
        var admin = new Admin { UserName = options.AdminUser };
        admin.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Admin>>().HashPassword(admin, password);
        db.Admins.Add(admin);
        db.SaveChanges();
        if (generated)
            app.Logger.LogWarning("已建立管理员账号 {User}，初始密码 {Password}。请登录后立即修改（此密码只显示这一次）。", admin.UserName, password);
        else
            app.Logger.LogWarning("已按配置建立管理员账号 {User}。请登录后修改密码，并清空配置里的 AdminPassword。", admin.UserName);
    }
}

app.UseForwardedHeaders();

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapRazorPages();
app.MapPublicEndpoints();
app.MapUploadEndpoints(options);

app.Run();
