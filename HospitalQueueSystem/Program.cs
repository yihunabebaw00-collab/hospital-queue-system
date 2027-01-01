using System.Globalization;
using System.Security.Claims;
using HospitalQueueSystem.BackgroundWorkers;
using HospitalQueueSystem.Data;
using HospitalQueueSystem.Events;
using HospitalQueueSystem.Hubs;
using HospitalQueueSystem.Models;
using HospitalQueueSystem.Services;
using Microsoft.AspNetCore.Authentication;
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
        options.LoginPath = "/Account/Login";
        options.AccessDeniedPath = "/Account/AccessDenied";
        options.LogoutPath = "/Account/Logout";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Events.OnValidatePrincipal = async context =>
        {
            var userIdStr = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdStr, out var userId))
            {
                context.RejectPrincipal();
                return;
            }

            var db = context.HttpContext.RequestServices.GetRequiredService<ApplicationDbContext>();
            var user = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
            if (user == null || !user.IsActive || user.IsBlocked)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync("HospitalCookieAuth");
                return;
            }

            // Immediately enforce MaintenanceMode even on already-authenticated sessions
            if (user.Role != UserRole.SuperAdmin)
            {
                var maintenance = await db.SystemSettings.AsNoTracking().Select(s => s.MaintenanceMode).FirstOrDefaultAsync();
                if (maintenance)
                {
                    context.RejectPrincipal();
                    await context.HttpContext.SignOutAsync("HospitalCookieAuth");
                }
            }
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("DefaultConnection")));

builder.Services.AddSingleton<SlotLockService>();
builder.Services.AddSingleton<SystemHealthTracker>();
builder.Services.AddSingleton<ReportQueueChannel>();
builder.Services.AddSingleton<INotificationSender, LoggingNotificationSender>();
builder.Services.AddScoped<CodeGenerator>();
builder.Services.AddScoped<PermissionService>();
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
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    await DbInitializer.InitializeAsync(db, app.Configuration, logger);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

// Baseline security headers
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next();
});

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
