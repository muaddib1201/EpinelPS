using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using EpinelPS.Database;
using EpinelPS.Models;
using EpinelPS.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Paseto;
using Paseto.Builder;

internal static class OverloadHttpChecks
{
    internal static async Task Run(CoreInfo core)
    {
        const ulong id = 990001;
        core.LauncherTokenKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        string connection = $"Data Source={Path.Combine(AppContext.BaseDirectory,"ol-test.db")}";
        GameContext.InitializeOptions(connection, "sqlite");
        using (var db = GameContext.CreateNew())
        {
            db.Database.EnsureDeleted();
            db.Database.EnsureCreated();
            db.SdkUsers.Add(new SdkUser { ID=id, Email="ol-test.invalid", PasswordHash="unused", IsAdmin=true, PlayerName="Test" });
            db.Users.Add(new GameUser {ID=id,Nickname="Test"});
            db.SaveChanges();
        }
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Error);
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback,0));
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddDbContext<GameContext>(o => o.UseSqlite(connection));
        builder.Services.AddScoped<MessengerAdminService>();
        builder.Services.AddControllersWithViews().AddApplicationPart(typeof(GameContext).Assembly);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        var handler = new HttpClientHandler { AllowAutoRedirect=false, UseProxy=false };
        using var client = new HttpClient(handler) { BaseAddress=new Uri(app.Urls.Single()) };
        const string url = "/admin/Users/Equipment/990001";
        const string slot = url + "/1001";
        if ((await client.GetAsync(url)).StatusCode != HttpStatusCode.Unauthorized) throw new Exception("anonymous access");
        string token = new PasetoBuilder().Use(ProtocolVersion.V4, Purpose.Local)
            .WithKey(core.LauncherTokenKey, Encryption.SymmetricKey).AddClaim("userId",id)
            .Expiration(DateTime.UtcNow.AddMinutes(2)).Encode();
        handler.CookieContainer.Add(client.BaseAddress, new Cookie("token",token));
        var html = await client.GetStringAsync("/admin/Users/Modify/990001");
        if (!html.Contains("id=\"ol-editor\"")) throw new Exception("editor not rendered");
        var csrf = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]+value=\"([^\"]+)\"").Groups[1].Value;
        var catalog = await client.GetStringAsync(url + "?lang=zh");
        var view = await client.GetStringAsync(slot);
        if (JsonDocument.Parse(catalog).RootElement.GetProperty("effects").GetArrayLength()!=135) throw new Exception("invalid catalog");
        var command = new GearPatch(JsonDocument.Parse(view).RootElement.GetProperty("revision").GetString()!,
            [new GearChoice(0,5,[7000515,7000715,7000815])]);
        if ((await client.PostAsJsonAsync(slot,command)).StatusCode != HttpStatusCode.BadRequest) throw new Exception("missing CSRF accepted");
        client.DefaultRequestHeaders.Add("RequestVerificationToken",csrf);
        var saved = await client.PostAsJsonAsync(slot,command);
        saved.EnsureSuccessStatusCode();
        if ((await client.PostAsJsonAsync(slot,command)).StatusCode != HttpStatusCode.Conflict) throw new Exception("stale edit accepted");
        var refreshed = await client.GetFromJsonAsync<GearView>(slot);
        if (refreshed?.Slots[0].Effects[2] != 7000815) throw new Exception("edited option missing");
        if (refreshed.Recommendation is not { Slug: "quiry-blind-rudolph", Slots.Length: 4 } plan)
            throw new Exception("missing wiki snapshot");
        var apply = await client.PostAsJsonAsync(slot,new GearPatch(refreshed.Revision,plan.Slots,true));
        apply.EnsureSuccessStatusCode();
        var actual = await client.GetFromJsonAsync<GearView>(slot);
        if (actual == null || !actual.Slots.All(s => s.Overload && s.Level == 5 && s.Effects.SequenceEqual(plan.Slots[s.Slot].Effects)))
            throw new Exception("one click differs from preview");
        if (Environment.GetEnvironmentVariable("OL_RENDER_TEST")=="1")
        {
            File.WriteAllText("gear-render.html",html.Replace(csrf,"test"));
            File.WriteAllText("gear-catalog.json",catalog);
            File.WriteAllText("gear-view.json",view);
            File.WriteAllText("gear-applied.json",await client.GetStringAsync(slot));
            File.WriteAllText("gear-missing.json",await client.GetStringAsync(url+"/1002"));
        }
    }
}
