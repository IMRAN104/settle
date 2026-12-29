using Microsoft.EntityFrameworkCore;
using Settle.Web.Components;
using Settle.Web.Data;
using Settle.Web.Localization;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddDbContextFactory<HouseBook>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("Settle") ?? "Data Source=settle.db"));
builder.Services.AddSingleton<BookStore>();
builder.Services.AddSettleLocalization();

var app = builder.Build();
await app.Services.GetRequiredService<BookStore>().Initialize();
app.UseRequestLocalization(Languages.RequestOptions());
app.UseStaticFiles();
app.UseAntiforgery();
app.MapCultureEndpoint();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
