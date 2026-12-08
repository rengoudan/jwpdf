using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace JwSteel.UpdateServer;

/// <summary>客户端回传的内容</summary>
public sealed record CheckInRequest(string? MachineCode, string? HostName, string? AppVersion, string? Channel);

/// <summary>客户端用的接口：更新清单、下载、机器码回传。都不需要登录。</summary>
public static partial class PublicEndpoints
{
    public const string CheckInLimit = "checkin";

    [GeneratedRegex(@"^[A-Za-z0-9_-]{8,128}$")]
    private static partial Regex MachineCodePattern();

    private static readonly JsonSerializerOptions FeedJson = new() { PropertyNamingPolicy = null };

    public static void MapPublicEndpoints(this WebApplication app)
    {
        // Velopack 的更新源：releases.{通道}.json 和更新包在同一个地址下
        app.MapGet("/feed/{channel}/{fileName}", async (string channel, string fileName, HttpContext ctx, Db db, StoragePaths paths, UpdateOptions options) =>
        {
            string? ch = Channels.Normalize(channel);
            if (ch == null) return Results.NotFound();
            var releases = await Feed.VisibleAsync(db, ch);
            if (fileName.StartsWith("releases.", StringComparison.OrdinalIgnoreCase) && fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Headers.CacheControl = "no-store";
                return Results.Json(Feed.Build(releases, options.PackageId), FeedJson);
            }
            var hit = releases.SelectMany(r => r.Assets.Select(a => (Release: r, Asset: a)))
                .FirstOrDefault(x => x.Asset.Type != AssetType.Setup && x.Asset.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase));
            return hit.Asset == null ? Results.NotFound() : await SendAsync(ctx, db, paths, hit.Release, hit.Asset);
        });

        // 安装包的固定地址（官网、邮件里用）。?channel=beta 取试用版。
        app.MapGet("/download/latest", async (string? channel, HttpContext ctx, Db db, StoragePaths paths) =>
        {
            string ch = Channels.Normalize(channel) ?? Channels.Stable;
            var release = (await Feed.VisibleAsync(db, ch)).FirstOrDefault(r => r.Assets.Any(a => a.Type == AssetType.Setup));
            return release == null
                ? Results.NotFound("还没有可下载的安装包")
                : await SendAsync(ctx, db, paths, release, release.Assets.First(a => a.Type == AssetType.Setup));
        });

        // 机器码回传：第一次回传时登记（默认启用），返回是否可用和升级策略
        app.MapPost("/api/client/checkin", async (CheckInRequest request, HttpContext ctx, Db db) =>
        {
            string code = request.MachineCode?.Trim() ?? "";
            if (!MachineCodePattern().IsMatch(code)) return Results.BadRequest(new { error = "invalid machineCode" });
            string channel = Channels.Normalize(request.Channel) ?? Channels.Stable;
            string version = SemVer.IsValid(request.AppVersion?.Trim()) ? request.AppVersion!.Trim() : "";
            var now = DateTime.UtcNow;

            var machine = await db.Machines.FirstOrDefaultAsync(x => x.Code == code);
            if (machine == null)
            {
                machine = new Machine { Code = code, Enabled = true, FirstSeen = now };
                db.Machines.Add(machine);
            }
            machine.HostName = Limit(request.HostName, 64);
            machine.AppVersion = version;
            machine.Channel = channel;
            machine.LastIp = ctx.Connection.RemoteIpAddress?.ToString() ?? "";
            machine.LastSeen = now;
            machine.CheckIns++;
            try { await db.SaveChangesAsync(); }
            catch (DbUpdateException)
            {
                // 同一台机器的两次回传同时到达、都当成第一次登记时，后到的一方只读状态
                db.ChangeTracker.Clear();
                machine = await db.Machines.AsNoTracking().FirstAsync(x => x.Code == code);
            }

            var policy = await Policy.LoadAsync(db);
            string min = policy.GetValueOrDefault(Policy.MinKey(channel), "");
            string? latest = (await Feed.VisibleAsync(db, channel)).FirstOrDefault()?.Version;
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Json(new
            {
                enabled = machine.Enabled,
                message = machine.Enabled ? "" : policy.GetValueOrDefault(Policy.DisabledMessageKey, ""),
                channel,
                latestVersion = latest ?? "",
                minSupportedVersion = min,
                mustUpdate = version != "" && SemVer.IsValid(min) && SemVer.Compare(version, min) < 0,
                notice = policy.GetValueOrDefault(Policy.NoticeKey(channel), ""),
            });
        })
        .RequireRateLimiting(CheckInLimit)
        .WithMetadata(new RequestSizeLimitAttribute(8 * 1024));
    }

    private static string Limit(string? text, int max)
    {
        text = text?.Trim() ?? "";
        return text.Length > max ? text[..max] : text;
    }

    private static async Task<IResult> SendAsync(HttpContext ctx, Db db, StoragePaths paths, Release release, Asset asset)
    {
        string path = paths.AssetFile(release.Version, asset.FileName);
        if (!File.Exists(path)) return Results.NotFound();
        // 断点续传的后续请求不重复计数
        var range = ctx.Request.GetTypedHeaders().Range;
        if (HttpMethods.IsGet(ctx.Request.Method) && (range == null || range.Ranges.All(r => r.From is null or 0)))
            await db.Assets.Where(a => a.Id == asset.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.Downloads, a => a.Downloads + 1));
        return Results.File(path, "application/octet-stream", asset.FileName, enableRangeProcessing: true);
    }
}

/// <summary>上传更新包：后台页面（登录）和发布脚本（令牌）共用同一段处理。</summary>
public static class UploadEndpoints
{
    public static void MapUploadEndpoints(this WebApplication app, UpdateOptions options)
    {
        long limit = options.MaxUploadMegabytes * 1024L * 1024L;

        // 后台页面的上传表单
        app.MapPost("/admin/upload", async (HttpContext ctx, PackageStore store, [FromForm] IFormFileCollection files, [FromForm] string? version, CancellationToken ct) =>
        {
            var result = await store.ImportAsync(files, version, ctx.User.Identity?.Name ?? "?", ct);
            if (result.Error != null) return Results.Redirect("/Upload?error=" + Uri.EscapeDataString(result.Error));
            var first = result.Releases.OrderByDescending(r => r.Version, SemVer.Comparer).First();
            return Results.Redirect($"/Release/{first.Id}?note=" + Uri.EscapeDataString(string.Join("\n", result.Notes)));
        })
        .RequireAuthorization()
        .WithMetadata(new RequestSizeLimitAttribute(limit))
        .WithFormOptions(multipartBodyLengthLimit: limit);

        // 发布脚本用：Authorization: Bearer <令牌>，multipart 的 files 字段放文件
        app.MapPost("/api/admin/releases", async (HttpContext ctx, Db db, PackageStore store, CancellationToken ct) =>
        {
            // 先验证令牌，再读上传的内容
            string? actor = await Tokens.AuthenticateAsync(db, ctx.Request);
            if (actor == null) return Results.Unauthorized();
            if (!ctx.Request.HasFormContentType) return Results.BadRequest(new { error = "请用 multipart/form-data 上传" });
            var form = await ctx.Request.ReadFormAsync(ct);
            var result = await store.ImportAsync(form.Files, form["version"].ToString(), actor, ct);
            if (result.Error != null) return Results.BadRequest(new { error = result.Error, notes = result.Notes });
            return Results.Ok(new
            {
                releases = result.Releases.Select(r => new { r.Id, r.Version, status = r.Status.ToString() }),
                notes = result.Notes,
            });
        })
        .DisableAntiforgery()
        .WithMetadata(new RequestSizeLimitAttribute(limit))
        .WithFormOptions(multipartBodyLengthLimit: limit);
    }
}
