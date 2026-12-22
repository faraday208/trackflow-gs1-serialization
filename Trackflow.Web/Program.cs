using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Trackflow.Web;
using Trackflow.Web.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// The panel is served by the API it talks to: same origin, no CORS, no key
builder.Services.AddScoped(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped<TrackflowApi>();
builder.Services.AddScoped<PanelMeta>();
builder.Services.AddScoped<OperatorSession>();
builder.Services.AddScoped<BrowseChoice>();

var host = builder.Build();
// Whether the visitor is signed in is known before the first screen draws (a failure only means "not signed in")
await host.Services.GetRequiredService<OperatorSession>().LoadAsync();
await host.RunAsync();
