using System.Globalization;
using HospitalQueueSystem.BackgroundWorkers;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Localization;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, ".dataprotection-keys")));

builder.Services.AddControllersWithViews();
builder.Services.AddSignalR();

builder.Services.AddAuthentication("HospitalCookieAuth")
    .AddCookie("HospitalCookieAuth", options =>
    {
        options.LoginPath = "/Account/Register"; // not signed in -> Register page
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.LogoutPath = "/Account/Logout";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });

builder.Services.AddAuthorization();

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddSingleton<SlotLockService>();
builder.Services.AddSingleton<SystemHealthTracker>();
builder.Services.AddSingleton<ReportQueueChannel>();
builder.Services.AddScoped<LocalizationService>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddScoped<NotificationEventHandler>();
builder.Services.AddScoped<DomainEventSubscribers>();
builder.Services.AddScoped<HospitalEventEmitter>();
builder.Services.AddScoped<ReportGenerator>();
builder.Services.AddScoped<AppointmentService>();
builder.Services.AddScoped<QueueService>();
builder.Services.AddScoped<LabService>();

builder.Services.AddHostedService<QueueTimeoutWorker>();
builder.Services.AddHostedService<ReminderWorker>();
builder.Services.AddHostedService<ReportGenerationWorker>();

var supportedCultures = new[]
{
    new CultureInfo("en"),
    new CultureInfo("am")
};

builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    options.DefaultRequestCulture = new RequestCulture("en");
    options.SupportedCultures = supportedCultures;
    options.SupportedUICultures = supportedCultures;
    options.RequestCultureProviders = new IRequestCultureProvider[]
    {
        new CookieRequestCultureProvider(),
        new QueryStringRequestCultureProvider()
    };
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await DbInitializer.InitializeAsync(db);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Index");
    app.UseHsts();
}

app.UseStaticFiles();
app.UseRouting();
app.UseRequestLocalization();
app.UseAuthentication();
app.UseAuthorization();

app.MapHub<QueueHub>("/queueHub");
app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();
