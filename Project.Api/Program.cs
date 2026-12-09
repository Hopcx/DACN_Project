
using Microsoft.EntityFrameworkCore;
using Project.Infrastructure.Persistence;
using Project.Application;
using Project.Infrastructure;
using System;
using Project.Api.Middlewares;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Serilog;
using Serilog.Events;
using Project.Api.Extensions;
using Project.Api.Filters;
using Project.Api.Services;
using System.Threading.RateLimiting;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;

namespace Project.Api
{
    public class Program
    {
        public static void Main(string[] args)
        {
            // ===== CÁCH CŨ: Logging mặc định (đã comment) =====
            //var builder = WebApplication.CreateBuilder(args);

            // ===== CÁCH MỚI: Serilog logging có cấu trúc =====
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .WriteTo.Console()
                .WriteTo.File("logs/log-.txt", rollingInterval: RollingInterval.Day)
                .CreateLogger();

            try
            {
                Log.Information("Bắt đầu khởi chạy ứng dụng web");

                var builder = WebApplication.CreateBuilder(args);

                // Thay thế logging mặc định bằng Serilog
                builder.Host.UseSerilog();

                // Đăng ký services
                builder.Services.AddControllers().ConfigureApiBehaviorOptions(options =>
                {
                    // Lỗi model binding/validation trả về cùng định dạng ApiResponse, thông báo tiếng Việt.
                    options.InvalidModelStateResponseFactory = context =>
                    {
                        var messages = Project.Api.Services.ValidationMessages.Collect(context.ModelState);
                        return new Microsoft.AspNetCore.Mvc.BadRequestObjectResult(
                            new { success = false, message = string.Join(" ", messages), data = messages });
                    };
                });

                // ===== CÁCH CŨ: Không có FluentValidation và AutoMapper (đã comment) =====
                //builder.Services.AddApplication();
                //builder.Services.AddInfrastructure(builder.Configuration);

                // ===== CÁCH MỚI: Có FluentValidation và AutoMapper =====
                builder.Services.AddApplication();
                builder.Services.AddInfrastructure(builder.Configuration);
                builder.Services.AddScoped<AttemptFinalizer>();
                builder.Services.AddScoped<AuditWriter>();
                builder.Services.AddScoped<BestEffortAudit>();
                builder.Services.AddScoped<PracticeFinalizer>();
                builder.Services.AddScoped<ClassRankingQuery>();
                builder.Services.AddScoped<ClassReportQuery>();
                // To-be T14: media — cấu hình kiểm ngay khi khởi động (QT14-4)
                builder.Services.AddSingleton(MediaSettings.From(builder.Configuration, builder.Environment, builder.Environment.WebRootPath));
                builder.Services.AddSingleton<IMediaStorage, LocalMediaStorage>();
                // To-be T11: ngưỡng phân tích (kiểm ngay khi khởi động) + worker bù QuestionOutcomes
                builder.Services.AddSingleton((builder.Configuration.GetSection("Analysis").Get<Project.Application.Services.AnalysisThresholds>()
                    ?? new Project.Application.Services.AnalysisThresholds()).Validate());
                builder.Services.AddHostedService<QuestionOutcomeBackfillService>();
                // To-be T22: phân tích chất lượng câu hỏi (Q22-3) và thành thạo có khoảng tin cậy (Q22-5) — cấu hình kiểm khi khởi động
                builder.Services.AddSingleton((builder.Configuration.GetSection("ItemAnalysis").Get<Project.Application.Services.ItemAnalysisOptions>()
                    ?? new Project.Application.Services.ItemAnalysisOptions()).Validate());
                builder.Services.AddSingleton((builder.Configuration.GetSection("Mastery").Get<Project.Application.Services.MasteryOptions>()
                    ?? new Project.Application.Services.MasteryOptions()).Validate());
                builder.Services.AddMemoryCache();
                builder.Services.AddScoped<ItemAnalysisQuery>();
                builder.Services.AddScoped<ChapterStore>();
                builder.Services.AddScoped<TagStore>();
                builder.Services.AddScoped<MisconceptionStore>();   // To-be T24
                builder.Services.AddScoped<MisconceptionQuery>();   // To-be T24
                // To-be T25: ngưỡng cờ "cần xem" + giới hạn sự kiện trình duyệt (kiểm khi khởi động)
                builder.Services.AddSingleton((builder.Configuration.GetSection("Integrity").Get<Project.Application.Services.IntegrityOptions>()
                    ?? new Project.Application.Services.IntegrityOptions()).Validate());
                // To-be T27 (Q27-2/3/10 a): AI tắt mặc định; bật cần Ai:Enabled = true + khóa ANTHROPIC_API_KEY (biến môi trường / user-secrets).
                // Provider "fake" (không gọi mạng) chỉ cho phép ở Development — dùng cho test/UAT.
                builder.Services.AddSingleton(Project.Api.Services.Ai.AiSetup.Create(builder.Configuration, builder.Environment));
                builder.Services.AddScoped<Project.Api.Services.Ai.AiExplanationStore>();
                builder.Services.AddScoped<Project.Api.Services.Ai.AiTutorService>();   // To-be T28
                builder.Services.AddScoped<Project.Api.Services.Ai.AiQuestionDraftService>();   // To-be T29
                builder.Services.AddScoped<Project.Api.Services.ExamBlueprintService>();   // To-be T29
                builder.Services.AddScoped<Project.Application.Interfaces.Services.IExamVariantService, Project.Api.Services.ExamVariantStore>();
                builder.Services.AddSingleton<IVerificationEmailSender, VerificationEmailSender>();
                builder.Services.AddHostedService<ExpiredAccessTokenCleanupService>();
                builder.Services.AddHostedService<ExpiredAttemptFinalizerService>();
                // To-be T9: chốt Thi thử quá hạn
                builder.Services.AddHostedService<ExpiredPracticeFinalizerService>();
                // Health: live = tiến trình chạy; ready = kết nối được SQL Server (G7)
                builder.Services.AddHealthChecks()
                    .AddCheck<Project.Api.HealthChecks.DatabaseHealthCheck>("db", tags: new[] { "ready" });
                // Review T20 N1: khóa DataProtection (mã hóa cookie antiforgery) phải bền qua các lần tạo lại container,
                // nếu không mỗi lần deploy mọi phiên đang đăng nhập hỏng CSRF ở /auth/refresh → bị đăng xuất.
                // Docker: DataProtection__KeysPath = volume riêng /var/lib/dacn/dp-keys. Không đặt → mặc định (hồ sơ người dùng).
                var dataProtectionKeys = builder.Configuration["DataProtection:KeysPath"];
                if (!string.IsNullOrWhiteSpace(dataProtectionKeys))
                    builder.Services.AddDataProtection().SetApplicationName("DACN")
                        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeys));
                builder.Services.AddScoped<AuthCsrfFilter>();
                builder.Services.AddAntiforgery(options =>
                {
                    options.HeaderName = "X-CSRF-TOKEN";
                    options.Cookie.Name = "__Secure-dacn-csrf";
                    options.Cookie.Path = "/web/auth";
                    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                    options.Cookie.SameSite = SameSiteMode.Lax;
                    options.Cookie.HttpOnly = true;
                });
                builder.Services.AddRateLimiter(options =>
                {
                    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                    options.OnRejected = async (context, token) =>
                    {
                        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                        await context.HttpContext.Response.WriteAsJsonAsync(new
                        {
                            success = false,
                            message = "Bạn thao tác quá nhanh. Vui lòng đợi khoảng 1 phút rồi thử lại."
                        }, token);
                    };
                    // To-be T28 (Q28-11 a): hạn mức đăng nhập/đăng ký cấu hình được (mặc định 5/phút/IP — production giữ nguyên);
                    // API test đặt cao để UAT không phải nghỉ 60 giây giữa các smoke
                    var authPublicLimit = builder.Configuration.GetValue("RateLimit:AuthPublicPermitLimit", 5);
                    if (authPublicLimit is < 1 or > 100000) throw new InvalidOperationException("RateLimit:AuthPublicPermitLimit phải từ 1 đến 100000.");
                    options.AddPolicy("auth-public", context => RateLimitPartition.GetFixedWindowLimiter(
                        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions { PermitLimit = authPublicLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
                    // Refresh/logout: hạn mức theo phiên (refresh cookie) + trần theo IP. Xem SessionRateLimits.
                    var sessionLimits = SessionRateLimits.Read(builder.Configuration);
                    options.AddPolicy("auth-session", context => SessionRateLimits.SessionPolicy(context, sessionLimits));
                    options.GlobalLimiter = SessionRateLimits.IpCeiling(sessionLimits);
                });

                // ===== CÁCH CŨ: Không có JWT Authentication (đã comment) =====
                //builder.Services.AddEndpointsApiExplorer();
                //builder.Services.AddSwaggerGen();

                // ===== CÁCH MỚI: JWT Authentication =====
                var jwtSettings = builder.Configuration.GetSection("JwtSettings");
                var secretKey = jwtSettings["SecretKey"]
                    ?? throw new InvalidOperationException("Chưa cấu hình JWT SecretKey");

                builder.Services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
                })
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuerSigningKey = true,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey)),
                        ValidateIssuer = true,
                        ValidIssuer = jwtSettings["Issuer"],
                        ValidateAudience = true,
                        ValidAudience = jwtSettings["Audience"],
                        ValidateLifetime = true,
                        ClockSkew = TimeSpan.Zero
                    };
                    options.Events = new JwtBearerEvents
                    {
                        OnTokenValidated = async context =>
                        {
                            var jti = context.Principal?.FindFirst(JwtRegisteredClaimNames.Jti)?.Value;
                            var userId = context.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                            if (string.IsNullOrWhiteSpace(jti) || !Guid.TryParse(userId, out var id))
                            {
                                context.Fail("JWT thiếu định danh phiên");
                                return;
                            }
                            var db = context.HttpContext.RequestServices.GetRequiredService<ProjectDACNDbContext>();
                            if (await db.BlackListTokens.AnyAsync(x => x.Token == jti) ||
                                !await db.Users.AnyAsync(x => x.Id == id && x.Status == 1 && x.EmailVerifiedAt != null))
                                context.Fail("Phiên không còn hợp lệ");
                        }
                    };
                });

                // Đăng ký Authorization theo Policy-based:
                // - Mỗi PermissionId sẽ map sang 1 Policy
                // - Khi gắn [Authorize(Policy = "ExamManagement")] framework sẽ tự kiểm tra claim "permission"
                // Tách cấu hình Authorization (policy-based) ra file Extension:
                // - Xem chi tiết tại: Project.Api/Extensions/AuthorizationExtensions.cs
                // - Tại đây chỉ cần gọi 1 dòng cho gọn Program.cs
                builder.Services.AddProjectAuthorization();

                // Đăng ký HttpContextAccessor + CurrentUserService để có hàm chung đọc thông tin user hiện tại
                builder.Services.AddHttpContextAccessor();
                builder.Services.AddScoped<Project.Application.Common.ICurrentUserService, Project.Api.Services.CurrentUserService>();

                builder.Services.AddEndpointsApiExplorer();
                builder.Services.AddSwaggerGen(c =>
                {
                    c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
                    {
                        Title = "DACN Project API",
                        Version = "v1",
                        Description = "API cho dự án DACN sử dụng xác thực JWT"
                    });

                    // Cấu hình JWT Bearer cho Swagger
                    c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                    {
                        Description = "Header Authorization theo chuẩn JWT. Nhập: 'Bearer {token}'",
                        Name = "Authorization",
                        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
                        Scheme = "Bearer"
                    });

                    c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
            {
                {
                    new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                    {
                        Reference = new Microsoft.OpenApi.Models.OpenApiReference
                        {
                            Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                            Id = "Bearer"
                        }
                    },
                    Array.Empty<string>()
                }
            });
                });

                var app = builder.Build();
                if (!app.Environment.IsDevelopment())
                {
                    var allowedOrigins = app.Configuration.GetSection("Security:AllowedOrigins").Get<string[]>();
                    if (allowedOrigins == null || allowedOrigins.Length == 0 ||
                        allowedOrigins.Any(x => !Uri.TryCreate(x, UriKind.Absolute, out var uri) || uri.Scheme != "https"))
                        throw new InvalidOperationException("Configure HTTPS Security:AllowedOrigins before startup");
                    var frontendUrl = app.Configuration["Mail:PublicFrontendUrl"];
                    if (!Uri.TryCreate(frontendUrl, UriKind.Absolute, out var frontendUri) || frontendUri.Scheme != "https")
                        throw new InvalidOperationException("Configure HTTPS Mail:PublicFrontendUrl before startup");
                    _ = app.Services.GetRequiredService<IVerificationEmailSender>();
                    // T20: khóa JWT phải đặt riêng cho môi trường chạy (biến môi trường/secret), không dùng khóa đã commit trong appsettings.json
                    var committedJwtKey = new ConfigurationBuilder().SetBasePath(app.Environment.ContentRootPath)
                        .AddJsonFile("appsettings.json", optional: true).Build()["JwtSettings:SecretKey"];
                    var jwtKey = app.Configuration["JwtSettings:SecretKey"] ?? "";
                    if (System.Text.Encoding.UTF8.GetByteCount(jwtKey) < 32 || jwtKey == committedJwtKey)
                        throw new InvalidOperationException("Configure a dedicated JwtSettings:SecretKey (>= 32 bytes, not the committed default) before startup");
                    if (!app.Configuration.GetValue("Mail:EnableSsl", true))
                        Log.Warning("Mail:EnableSsl = false ngoài Development — chỉ dùng cho diễn tập với máy nhận thư giả, không dùng khi chạy thật.");
                }

                // Cấu hình HTTP request pipeline
                if (app.Environment.IsDevelopment())
                {
                    app.UseSwagger();
                    app.UseSwaggerUI();
                }

                // ===== CÁCH CŨ: Exception middleware đơn giản (đã comment) =====
                //app.UseMiddleware<ExceptionMiddleware>();
                //app.UseHttpsRedirection();
                //app.UseAuthorization();

                // ===== CÁCH MỚI: Exception middleware với custom exception và logging =====
                // T20: sau reverse proxy — IP/scheme thật từ proxy tin cậy, trước mọi middleware dùng IP (rate limit) hay scheme
                var proxy = ReverseProxySettings.From(app.Configuration, app.Environment);
                if (proxy.Enabled) app.UseForwardedHeaders(proxy.ForwardedOptions());
                app.UseMiddleware<ExceptionMiddleware>();
                // Proxy đã ép HTTPS; healthcheck trong container gọi HTTP trực tiếp nên không chuyển hướng khi chạy sau proxy
                if (!proxy.Enabled) app.UseHttpsRedirection();
                // Review T14: trần thân request tải media = giới hạn cấu hình (Media:*) + phần dư multipart, đặt trước khi Kestrel đệm form
                var mediaUploadCap = app.Services.GetRequiredService<MediaSettings>().Limits.MaxUploadBytes + 64 * 1024;
                app.Use(async (context, next) =>
                {
                    if (HttpMethods.IsPost(context.Request.Method) && context.Request.Path.Equals("/web/media", StringComparison.OrdinalIgnoreCase) &&
                        context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                        size.MaxRequestBodySize = mediaUploadCap;
                    await next();
                });
                app.UseRouting();
                app.UseRateLimiter();
                // Middleware xác thực và phân quyền
                app.UseAuthentication();
                app.UseAuthorization();

                app.MapControllers();
                // FallbackPolicy yêu cầu đăng nhập nên hai endpoint health phải AllowAnonymous; response chỉ có Healthy/Unhealthy
                app.MapHealthChecks("/web/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
                { Predicate = _ => false }).AllowAnonymous();
                app.MapHealthChecks("/web/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
                { Predicate = check => check.Tags.Contains("ready") }).AllowAnonymous();

                Log.Information("Ứng dụng đã khởi động thành công");
                app.Run();
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "Ứng dụng khởi động thất bại");
                throw;
            }
            finally
            {
                Log.CloseAndFlush();
            }
        }

    }
}
