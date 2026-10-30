using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Alpheon.Application;
using Alpheon.Infrastructure.Engine;
using Alpheon.Infrastructure.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc.Testing;

internal static class TelegramSetupRunner
{
    public static async Task Main(string[] args)
    {
        var repo = Path.GetFullPath(args[0]);
        var fixture = args.Contains("--fixture");
        var port = fixture ? 5229 : 5227;
        var root = Path.GetFullPath(args[1]); Directory.CreateDirectory(root);
        var secretsId = XDocument.Load(Path.Combine(repo, "src/Alpheon.Web/Alpheon.Web.csproj")).Descendants("UserSecretsId").Single().Value;
        var secretsPath = fixture ? Path.Combine(root, "fixture-secrets.json") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "UserSecrets", secretsId, "secrets.json");
        using var api = new HttpClient { BaseAddress = new Uri(fixture ? "http://127.0.0.1:5229/" : "https://api.telegram.org/"), Timeout = TimeSpan.FromSeconds(28) };
        var state = new SetupState(repo, root, secretsPath, api, fixture);
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}").ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 8192);
        builder.Services.AddAntiforgery(o => { o.Cookie.Name = "Alpheon.TelegramSetup.Csrf"; o.Cookie.SameSite = SameSiteMode.Strict; o.Cookie.HttpOnly = true; });
        await using var app = builder.Build();
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Host.Host is not ("127.0.0.1" or "localhost")) { ctx.Response.StatusCode = 400; return; }
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["Referrer-Policy"] = "same-origin";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers["Content-Security-Policy"] = "default-src 'self'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
            try { await next(); }
            catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { }
            catch { if (!ctx.Response.HasStarted) { ctx.Response.StatusCode = 500; await ctx.Response.WriteAsync("İşlem tamamlanamadı. Anahtar çıktıya yazılmadı."); } }
        });
        app.MapGet("/", async (HttpContext ctx, IAntiforgery csrf) =>
        {
            var token = csrf.GetAndStoreTokens(ctx).RequestToken!;
            await Results.Content(Page(token, state), "text/html; charset=utf-8").ExecuteAsync(ctx);
        });
        app.MapPost("/configure", async (HttpContext ctx, IAntiforgery csrf) =>
        {
            var origin = ctx.Request.Headers.Origin.ToString();
            if (origin != $"http://127.0.0.1:{port}" && origin != $"http://localhost:{port}") return Results.BadRequest("Bu işlem yerel kurulum sayfasından yapılmalı.");
            try { await csrf.ValidateRequestAsync(ctx); } catch (AntiforgeryValidationException) { return Results.BadRequest("Sayfayı yenileyip tekrar deneyin."); }
            var form = await ctx.Request.ReadFormAsync();
            await state.ConfigureAsync(form["botToken"].ToString().Trim(), ctx.RequestAborted);
            return Results.Redirect("/");
        });
        app.MapGet("/status", () => Results.Json(new { state.BotUsername, state.Message, state.Started, state.PollState, fixture }));
        if (fixture) app.MapPost("/bot{ignored}/{method}", (string method) => Results.Json(method == "getMe"
            ? new { ok = true, result = (object)new { is_bot = true, username = "LocalTelegramSetupBot" } }
            : new { ok = true, result = (object)new { url = "" } }));
        app.MapPost("/stop", async (HttpContext ctx, IAntiforgery csrf) =>
        {
            try { await csrf.ValidateRequestAsync(ctx); } catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            app.Lifetime.StopApplication(); return Results.Ok();
        });
        await File.WriteAllTextAsync(Path.Combine(root, "host.json"), JsonSerializer.Serialize(new { pid = Environment.ProcessId, url = $"http://127.0.0.1:{port}/", fixture, secretsWrittenToUserProfileOnly = !fixture }));
        try { await app.RunAsync(); }
        finally { await state.DisposeAsync(); }
    }

    private static string Page(string csrf, SetupState state)
    {
        string E(string value) => HtmlEncoder.Default.Encode(value);
        return """
        <!doctype html><html lang="tr"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>Alpheon · Telegram kurulumu</title>
        <style>*{box-sizing:border-box}body{margin:0;background:#f4f7f5;color:#172d24;font:16px/1.65 system-ui,sans-serif}main{max-width:620px;margin:7vh auto;padding:28px}section{padding:28px;background:white;border:1px solid #d8e2dc;border-radius:16px}h1{font-size:28px;line-height:1.3}label{display:grid;gap:8px;font-weight:600}input{width:100%;min-height:48px;padding:10px 12px;border:1px solid #859e90;border-radius:8px;font:inherit}button,a.button{display:inline-block;min-height:46px;padding:11px 20px;border:0;border-radius:8px;background:#12664e;color:white;font:600 15px system-ui;text-decoration:none;cursor:pointer}button{margin-top:20px}input:focus-visible,button:focus-visible,a:focus-visible{outline:3px solid #12664e;outline-offset:3px}.note{font-size:14px;color:#52665b}.status{padding:14px;background:#eaf5ee;border:1px solid #b8d0c0;border-radius:8px;overflow-wrap:anywhere}@media(max-width:600px){main{margin:16px auto;padding:12px}section{padding:22px}}@media(forced-colors:active){section,.status{border:1px solid CanvasText}}</style>
        <main><section><p>ALPHEON</p><h1>Telegram bağlantısını hazırla</h1><p>BotFather’ın verdiği yeni anahtarı bu bilgisayardaki alana yapıştırın. Anahtar sohbet veya rapor çıktısına yazılmaz.</p>
        """ + (state.Message.Length == 0 ? "" : "<p class='status' role='status'>" + E(state.Message) + "</p>") +
        (state.Started ? "<p>Doğrulanan bot: <strong>@" + E(state.BotUsername) + "</strong></p><p>Alpheon’da oturum açın, <strong>Ayarlar → Telegram’a bağlan</strong> adımını izleyin. Botta <strong>Başlat</strong> düğmesine bastıktan sonra web ekranında hesabınızı onaylayın.</p><a class='button' href='http://127.0.0.1:5210/uygulama/ayarlar' target='_blank' rel='noopener'>Alpheon ayarlarını aç</a>" :
        "<form method='post' action='/configure'><input type='hidden' name='__RequestVerificationToken' value='" + E(csrf) + "'><label>Yeni bot anahtarı<input type='password' name='botToken' autocomplete='off' spellcheck='false' maxlength='180' required></label><button type='submit'>Doğrula ve bağlantıyı hazırla</button></form>") +
        "<p class='note'>Anahtarı bu sohbete göndermeyin. Bu sayfa yalnız bu bilgisayardan erişilebilir. Doğrulama Telegram’ın resmî API adresinde yapılır.</p><form method='post' action='/stop'><input type='hidden' name='__RequestVerificationToken' value='" + E(csrf) + "'><button type='submit'>Geçici kurulum oturumunu kapat</button></form></section></main></html>";
    }
}

internal sealed class SetupState(string repo, string root, string secretsPath, HttpClient api, bool fixture) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private SetupFactory? main;
    private Task? polling;
    private string botToken = "";
    public string BotUsername { get; private set; } = "";
    public string Message { get; private set; } = "";
    public string PollState { get; private set; } = "NotStarted";
    public bool Started { get; private set; }

    public async Task ConfigureAsync(string supplied, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if (Started) return;
            if (fixture && supplied != "123456789:LocalFixtureToken0123456789_not_a_key") { Message = "Sentetik test modu yalnız sabit test girdisini kabul eder. Gerçek anahtar kaydedilmedi."; return; }
            if (!Regex.IsMatch(supplied, @"^\d{5,20}:[A-Za-z0-9_-]{20,140}$")) { Message = "Anahtarın tamamını BotFather’dan kopyalayın."; return; }
            var me = await CallAsync(supplied, "getMe", new { }, token);
            if (!me.TryGetProperty("ok", out var ok) || ok.ValueKind != JsonValueKind.True || !me.GetProperty("result").GetProperty("is_bot").GetBoolean()) { Message = "Anahtar Telegram tarafından doğrulanamadı. Yeni anahtarı kontrol edin."; return; }
            var username = me.GetProperty("result").GetProperty("username").GetString();
            if (string.IsNullOrWhiteSpace(username) || username.Length > 64) { Message = "Bot kullanıcı adı doğrulanamadı."; return; }
            var hook = await CallAsync(supplied, "getWebhookInfo", new { }, token);
            if (!hook.GetProperty("ok").GetBoolean()) { Message = "Bot bağlantı durumu okunamadı."; return; }
            if (!string.IsNullOrEmpty(hook.GetProperty("result").GetProperty("url").GetString())) { Message = "Bu bot başka bir webhook’a bağlı. Mevcut bağlantıyı değiştirmedim."; return; }
            var json = File.Exists(secretsPath) ? JsonNode.Parse(await File.ReadAllTextAsync(secretsPath, token))!.AsObject() : new JsonObject();
            var webhookSecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            Set(json, "PythonEngine:Telegram:BotToken", supplied);
            Set(json, "PythonEngine:Telegram:BotUsername", username);
            Set(json, "PythonEngine:Telegram:WebhookSecret", webhookSecret);
            Directory.CreateDirectory(Path.GetDirectoryName(secretsPath)!);
            var temp = secretsPath + ".telegram-" + Guid.NewGuid().ToString("N");
            await File.WriteAllTextAsync(temp, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), token);
            File.Move(temp, secretsPath, overwrite: true);
            botToken = supplied; BotUsername = username;
            if (!fixture)
            {
                main = new SetupFactory(repo, supplied, username, webhookSecret); main.UseKestrel(5210);
                using var client = main.CreateClient();
                polling = PollAsync(lifetime.Token);
            }
            Started = true;
            Message = "Bot doğrulandı ve yerel Alpheon yapılandırmasına kaydedildi. Şimdi hesabınızı eşleştirebilirsiniz.";
            await File.WriteAllTextAsync(Path.Combine(root, "configured.json"), JsonSerializer.Serialize(new { configured = true, botUsername = username, fixture, at = DateTimeOffset.UtcNow }), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { Message = "Bağlantı hazırlığı tamamlanamadı. Anahtar çıktıya yazılmadı; yeniden deneyebilirsiniz."; }
        finally { gate.Release(); }
    }

    private async Task<JsonElement> CallAsync(string secret, string method, object body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"./bot{secret}/{method}") { Content = JsonContent.Create(body) };
        using var response = await api.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.Content.Headers.ContentLength > 262144) throw new InvalidDataException();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream(); var chunk = new byte[8192]; int count;
        while ((count = await stream.ReadAsync(chunk, token)) > 0) { if (buffer.Length + count > 262144) throw new InvalidDataException(); await buffer.WriteAsync(chunk.AsMemory(0, count), token); }
        using var document = JsonDocument.Parse(buffer.ToArray()); return document.RootElement.Clone();
    }

    private async Task PollAsync(CancellationToken token)
    {
        long offset = 0;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var reply = await CallAsync(botToken, "getUpdates", new { offset, timeout = 20, limit = 20, allowed_updates = new[] { "message" } }, token);
                if (!reply.GetProperty("ok").GetBoolean()) { PollState = "ProviderConflictOrError"; return; }
                PollState = "WaitingForStart";
                foreach (var update in reply.GetProperty("result").EnumerateArray())
                {
                    var id = update.GetProperty("update_id").GetInt64();
                    if (update.TryGetProperty("message", out var message) && message.TryGetProperty("text", out var text) &&
                        text.GetString() is { } value && value.StartsWith("/start ", StringComparison.Ordinal) &&
                        message.GetProperty("chat").GetProperty("type").GetString() == "private")
                    {
                        await using var scope = main!.Services.CreateAsyncScope();
                        var result = await scope.ServiceProvider.GetRequiredService<ITelegramIntegrationService>().ProcessWebhookAsync(update.GetRawText(), token);
                        PollState = result.Code;
                    }
                    offset = Math.Max(offset, checked(id + 1));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch { PollState = "RetryingConnection"; try { await Task.Delay(3000, token); } catch (OperationCanceledException) { break; } }
        }
    }

    private static void Set(JsonObject root, string path, string value)
    {
        var flat = root.Select(x => x.Key).FirstOrDefault(k => k.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (flat is not null) { root[flat] = value; return; }
        var pieces = path.Split(':'); var current = root;
        foreach (var part in pieces[..^1])
        {
            var key = current.Select(x => x.Key).FirstOrDefault(k => k.Equals(part, StringComparison.OrdinalIgnoreCase));
            if (key is null || current[key] is not JsonObject child) { root[path] = value; return; }
            current = child;
        }
        var last = current.Select(x => x.Key).FirstOrDefault(k => k.Equals(pieces[^1], StringComparison.OrdinalIgnoreCase)) ?? pieces[^1];
        current[last] = value;
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync(); if (polling is not null) await polling;
        if (main is not null) await main.DisposeAsync(); lifetime.Dispose();
    }
}

internal sealed class SetupFactory(string repo, string token, string username, string webhookSecret) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseContentRoot(Path.Combine(repo, "src/Alpheon.Web")).UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["PythonEngine:AutoStart"] = "false", ["Logging:LogLevel:Default"] = "Warning" }));
        builder.ConfigureServices(services =>
        {
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType?.Namespace?.StartsWith("Alpheon") == true &&
                d.ImplementationType != typeof(PriceAlertWorker) && d.ImplementationType != typeof(TelegramDeliveryWorker)).ToArray()) services.Remove(d);
            services.PostConfigure<PythonEngineOptions>(o => { o.Telegram.BotToken = token; o.Telegram.BotUsername = username; o.Telegram.WebhookSecret = webhookSecret; });
        });
    }
}
