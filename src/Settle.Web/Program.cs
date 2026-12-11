using Microsoft.EntityFrameworkCore;
using Settle.Web.Components;
using Settle.Web.Data;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddDbContextFactory<HouseBook>(o =>
    o.UseSqlite(builder.Configuration.GetConnectionString("Settle") ?? "Data Source=settle.db"));
builder.Services.AddSingleton<BookStore>();

var app = builder.Build();
await app.Services.GetRequiredService<BookStore>().Initialize();
app.UseStaticFiles();
app.UseAntiforgery();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
