namespace RevolutionaryWebApp.Server;

using System;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Authorization;
using Controllers;
using Filters;
using Formatters;
using Hangfire;
using Hangfire.PostgreSql;
using Hubs;
using Jobs;
using Jobs.RegularlyScheduled;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Rewrite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Models;
using Services;
using Services.CdnStatistics;
using Services.Mailboxes;
using Services.Suggestions;
using Shared.Services;
using SharedBase.Utilities;
using StackExchange.Redis;
using Utilities;

public class Startup
{
    public Startup(IConfiguration configuration)
    {
        var extra = Environment.GetEnvironmentVariable("HACK_LOAD_EXTRA_ENVIRONMENT");

        if (extra != null)
        {
            var builder = new ConfigurationBuilder().AddConfiguration(configuration).AddJsonFile(extra);

            Configuration = builder.Build();
        }
        else
        {
            Configuration = configuration;
        }
    }

    public IConfiguration Configuration { get; }

    private string SharedStateRedisConnectionString =>
        Configuration.GetConnectionString("RedisSharedState") ?? string.Empty;

    // This method gets called by the runtime. Use this method to add services to the container.
    // For more information on how to configure your application, visit https://go.microsoft.com/fwlink/?LinkID=398940
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddOptions();
        services.AddHttpContextAccessor();

        ConnectionMultiplexer? redis = null;
        if (!string.IsNullOrEmpty(SharedStateRedisConnectionString))
        {
            redis = ConnectionMultiplexer.Connect(SharedStateRedisConnectionString);

            services.AddSingleton<IConnectionMultiplexer>(redis);

            services.AddStackExchangeRedisCache(options =>
            {
                options.ConfigurationOptions = ConfigurationOptions.Parse(SharedStateRedisConnectionString);

                // Silent background retry
                options.ConfigurationOptions.AbortOnConnectFail = false;

                options.Configuration = SharedStateRedisConnectionString;

                // This already works for channel prefix
                options.InstanceName = "ThriveWebSharedCache";
            });
        }

        services.AddSingleton<IDownloadQuota, DownloadQuota>();
        services.AddSingleton<IHubConnectionLimiter, HubConnectionLimiter>();
        services.AddHostedService<HubConnectionLeaseRefresher>();

        // This has to be always created when not needed to make EF tool work
        services.AddDbContextPool<ProtectionKeyContext>(opts =>
        {
            opts.UseSnakeCaseNamingConvention();
            opts.UseNpgsql(Configuration.GetConnectionString("KeyDBConnection"));
        });

        var hasKeysDb = !string.IsNullOrWhiteSpace(Configuration.GetConnectionString("KeyDBConnection"));

        if (hasKeysDb || redis != null)
        {
            var certificate = X509Certificate2.CreateFromPem(Configuration["DataProtection:Certificate"],
                Configuration["DataProtection:KeyPEM"]);

            if (certificate == null || !certificate.HasPrivateKey)
            {
                throw new CryptographicException("Invalid certificate for key protection.");
            }

            // Set up data protection storage. Database is vastly preferred in production use.
            if (hasKeysDb)
            {
                services.AddDataProtection()
                    .PersistKeysToDbContext<ProtectionKeyContext>()
                    .ProtectKeysWithCertificate(certificate)
                    .SetDefaultKeyLifetime(TimeSpan.FromDays(90))
                    .SetApplicationName("RevolutionaryWebApp");
            }
            else
            {
                if (redis == null)
                    throw new Exception("Either redis or key storage database is required");

                Console.WriteLine("Using redis for data protection, this is only recommended in development usage");

                services.AddDataProtection()
                    .PersistKeysToStackExchangeRedis(redis, "RevolutionaryWebDataProtectionKeys")
                    .ProtectKeysWithCertificate(certificate)
                    .SetDefaultKeyLifetime(TimeSpan.FromDays(90))
                    .SetApplicationName("RevolutionaryWebApp");
            }
        }
        else
        {
            Console.WriteLine("No data protection storage configured, this should only be allowed in EF scripts");
            services.AddDataProtection().SetApplicationName("RevolutionaryWebApp");
        }

        services.AddMemoryCache();

        // Our custom cache, where we limit the total size, used only by our controllers we can make use of this cache
        // properly
        services.AddSingleton<CustomMemoryCache>();

        // TODO: message pack protocol
        if (!string.IsNullOrEmpty(SharedStateRedisConnectionString))
        {
            services.AddSignalR().AddStackExchangeRedis(SharedStateRedisConnectionString,
                options =>
                {
                    options.Configuration.ChannelPrefix =
                        new RedisChannel("ThriveWebNotifications", RedisChannel.PatternMode.Literal);
                });
        }
        else
        {
            services.AddSignalR();
        }

        services.AddSingleton<IModelUpdateNotificationSender, ModelUpdateNotificationSender>();

        // Caching used for expensive API endpoints
        services.AddOutputCache(options =>
        {
            options.DefaultExpirationTimeSpan = TimeSpan.FromMinutes(5);

            options.UseCaseSensitivePaths = true;
            options.MaximumBodySize = GlobalConstants.MEBIBYTE * 4;

            // NOTE: this protects in general with access attributes, however any custom checks won't be protected.
            // Thus, any endpoint adding output cache needs to be carefully inspected to make sure it rejects caching
            // or doesn't do any of these dangerous things.
            // Also note that this does not cache per user. Only filtering based on the access attributes. So all users
            // with access get the same results.
            options.AddPolicy("Authenticated", policy => policy.AddPolicy<AuthorizationOutputCachePolicy>());

            // Note the default or these policies do not check access!
            options.AddPolicy("ShortLived", builder =>
                builder.Expire(TimeSpan.FromSeconds(30)));
        });

        // This caching allows automatically setting the response header, so we also use this to save on some code
        services.AddResponseCaching(options => { options.MaximumBodySize = GlobalConstants.MEBIBYTE * 4; });

        services.AddControllersWithViews(options => { options.OutputFormatters.Add(new HtmlTextFormatter()); })
            .AddJsonOptions(_ =>
            {
                // Custom serializers for now also need to be configured in NotificationHelpers.ReceiveNotification
                // As well as in the Client project

                // This doesn't seem to do anything...
                // So manual deserialize on the client needs a case-insensitive mode on
                // options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
            });

        services.AddRazorPages();

        services.AddResponseCompression(opts =>
        {
            opts.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["application/octet-stream"]);
        });

        // Built-in aspnet rate limit configuration
        var limitOptions = new MyRateLimitOptions();
        Configuration.GetSection("RateLimits").Bind(limitOptions);

        services.AddRateLimiter(limiterOptions =>
        {
            limiterOptions.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiterOptions.OnRejected = CustomRateLimiter.OnRejected;

            limiterOptions.GlobalLimiter = CustomRateLimiter.CreateGlobalLimiter(limitOptions);

            CustomRateLimiter.CreateLoginLimiter(limiterOptions, limitOptions);
            CustomRateLimiter.CreateRegistrationLimiter(limiterOptions, limitOptions);
            CustomRateLimiter.CreateCodeRedeemLimiter(limiterOptions, limitOptions);
            CustomRateLimiter.CreateEmailVerificationLimiter(limiterOptions, limitOptions);
            CustomRateLimiter.CreateCrashReportLimiter(limiterOptions, limitOptions);
            CustomRateLimiter.CreateStackwalkLimiter(limiterOptions, limitOptions);
            CustomRateLimiter.CreateUploadLimiter(limiterOptions, limitOptions);
            CustomRateLimiter.CreatePasswordResetLimiter(limiterOptions, limitOptions);
            CustomRateLimiter.CreateSuggestionPostLimiter(limiterOptions, limitOptions);
        });

        services.AddDbContextPool<ApplicationDbContext>(opts =>
        {
            opts.UseSnakeCaseNamingConvention();
            opts.UseNpgsql(Configuration.GetConnectionString("WebApiConnection"));
            ApplicationDbContext.ConfigureWarnings(opts);

#if DEBUG
            opts.EnableSensitiveDataLogging();
#endif
        });

        // Can't currently be pooled due to the IModelUpdateNotificationSender that is a second constructor
        // parameter
        services.AddDbContext<NotificationsEnabledDb>(opts =>
        {
            opts.UseSnakeCaseNamingConvention();
            opts.UseNpgsql(Configuration.GetConnectionString("WebApiConnection"));
            ApplicationDbContext.ConfigureWarnings(opts);

#if DEBUG
            opts.EnableSensitiveDataLogging();
#endif
        });

        // services.AddIdentity<User, IdentityRole<long>>().AddEntityFrameworkStores<ApplicationDbContext>();

        // For now the same DB is used for jobs
        services.AddHangfire(opts =>
        {
            opts.UsePostgreSqlStorage(
                sqlOptions =>
                {
                    sqlOptions.UseNpgsqlConnection(Configuration.GetConnectionString("WebApiConnection"));
                },
                new PostgreSqlStorageOptions
                {
                    QueuePollInterval = TimeSpan.FromSeconds(3),
                });
            opts.SetDataCompatibilityLevel(CompatibilityLevel.Version_170);
            opts.UseSimpleAssemblyNameTypeSerializer();
            opts.UseDefaultTypeSerializer();
        });

        services.AddHangfireServer(opts =>
        {
            opts.WorkerCount = Convert.ToInt32(Configuration["Tasks:ThreadCount"]);
            opts.SchedulePollingInterval = TimeSpan.FromSeconds(10);
        });

        if (!string.IsNullOrEmpty(Configuration["Crashes:StackwalkService"]))
        {
            // Create additional worker pool if we have stackwalk available
            services.AddHangfireServer(opts =>
            {
                opts.Queues = new[] { "stackwalk" };
                opts.WorkerCount = 1;
            });
        }

        services.AddControllers(options =>
        {
            options.ModelMetadataDetailsProviders.Add(new RequiredBindingMetadataProvider());
            options.Filters.Add(new HttpResponseExceptionFilter());
        });

        services.AddHttpClient();
        services.AddHttpClient(Options.DefaultName, httpClient =>
        {
            httpClient.AddDevCenterUserAgent();
            httpClient.Timeout = TimeSpan.FromMinutes(1);
        });
        services.AddHttpClient("github", httpClient =>
        {
            httpClient.BaseAddress = new Uri("https://api.github.com/");
            httpClient.DefaultRequestHeaders.Add(HeaderNames.Accept, "application/vnd.github.v3+json");
            httpClient.AddDevCenterUserAgent();
            httpClient.Timeout = TimeSpan.FromMinutes(1);
        });
        services.AddHttpClient("stackwalk", httpClient =>
        {
            httpClient.Timeout = TimeSpan.FromSeconds(120);
            httpClient.AddDevCenterUserAgent();
            httpClient.Timeout = TimeSpan.FromMinutes(3);
        });
        services.AddHttpClient("discourse", httpClient =>
        {
            httpClient.Timeout = TimeSpan.FromSeconds(80);
            httpClient.AddDevCenterUserAgent();
            httpClient.Timeout = TimeSpan.FromMinutes(1);
        });
        services.AddHttpClient("bunny", httpClient =>
        {
            httpClient.BaseAddress = new Uri("https://api.bunny.net/");
            httpClient.AddDevCenterUserAgent();
            httpClient.Timeout = TimeSpan.FromMinutes(1);
        });
        services.AddHttpClient(BunnyLogAPI.HttpClientName, httpClient =>
        {
            httpClient.BaseAddress = new Uri("https://logging.bunnycdn.com/");
            httpClient.AddDevCenterUserAgent();
            httpClient.Timeout = TimeSpan.FromMinutes(2);
        });

        services.AddSingleton<IRegistrationStatus, RegistrationStatus>();
        services.AddSingleton<ITokenGenerator, TokenGenerator>();
        services.AddSingleton<ITokenVerifier, TokenVerifier>();
        services.AddSingleton<RedirectVerifier>();
        services.AddSingleton<StaticHomePageNotice>();
        services.AddSingleton<LfsDownloadUrls>();
        services.AddSingleton<IGeneralRemoteDownloadUrls, GeneralRemoteDownloadUrls>();
        services.AddSingleton<ILocalTempFileLocks, LocalTempFileLocks>();
        services.AddSingleton<IRemoteResourceHashCalculator, RemoteResourceHashCalculator>();
        services.AddSingleton<MarkdownService>();
        services.AddSingleton<SteamPostConverter>();
        services.AddSingleton<HtmlSanitizerService>();
        services.AddSingleton<IMarkdownBbCodeService, MarkdownBbCodeService>();
        services.AddSingleton<IMediaLinkConverter, MediaLinkConverter>();
        services.AddSingleton<IPageRenderer, PageRenderer>();
        services.AddSingleton<WikiContentService>();
        services.AddSingleton<WikiExportService>();
        services.AddSingleton<IMediaViewUrls, MediaViewUrls>();
        services.AddSingleton<SiteConfigForClientGenerator>();
        services.AddSingleton<HealthTracker>();
        services.AddSingleton<ImageGenerator>();
        services.AddSingleton<SuggestionPageCache>();
        services.AddSingleton<SuggestionLoginHandoff>();

        services.AddSingleton(TimeProvider.System);

        services.AddScoped<IPatreonAPI, PatreonAPI>();
        services.AddScoped<TwoFactorService>();
        services.AddScoped<SudoModeService>();
        services.AddScoped<SuggestionDailyLimits>();
        services.AddScoped<SuggestionNotifier>();
        services.AddScoped<UserReportCreator>();
        services.AddScoped<SuggestionService>();
        services.AddScoped<IGithubOAuthClient, GithubOAuthClient>();
        services.AddSingleton<IPatreonCreatorAPI, PatreonCreatorAPI>();
        services.AddScoped<LfsRemoteStorage>();
        services.AddScoped<IGeneralRemoteStorage, GeneralRemoteStorage>();
        services.AddScoped<IUploadFileStorage, UploadFileStorage>();
        services.AddScoped<IMediaStorage, MediaStorage>();
        services.AddScoped<IDevForumAPI, DevForumAPI>();
        services.AddScoped<ICommunityForumAPI, CommunityForumAPI>();
        services.AddScoped<IGithubCommitStatusReporter, GithubCommitStatusReporter>();
        services.AddScoped<ITranslationGithubTokenProvider, TranslationGithubTokenProvider>();
        services.AddScoped<DiscordNotifications>();
        services.AddScoped<ModerationSessionService>();
        services.AddScoped<ModerationService>();
        services.AddScoped<IMailQueue, MailToQueueSender>();
        services.AddScoped<ICLASignatureStorage, CLASignatureStorage>();
        services.AddScoped<ICLAExemptions, CLAExemptions>();
        services.AddScoped<IStackwalk, Stackwalk>();
        services.AddScoped<IStackwalkSymbolPreparer, StackwalkSymbolPreparer>();
        services.AddScoped<IFileDownloader, FileDownloader>();

        services.AddSingleton(_ => CdnLogSettings.Load(Configuration));
        services.AddSingleton<CdnLogClassifier>();
        services.AddSingleton<IBunnyLogAPI, BunnyLogAPI>();
        services.AddSingleton<IDownloadTokenRecorder, DownloadTokenRecorder>();
        services.AddScoped<CdnStatisticsAggregation>();

        // Prefer the queue sender to not make operations wait for emails to be sent
        services.AddScoped<IMailSender, MailSender>();
        services.AddSingleton<MailboxConnections>();
        services.AddSingleton<MailboxSynchronizer>();
        services.AddScoped<MailboxOutbox>();
        services.AddSingleton<IMailboxFolderManager, MailboxFolderManager>();
        services.AddHostedService<MailboxImapWorker>();
        services.AddHostedService<MailboxDeliveryWorker>();
        services.AddScoped<EmailTokens>();

        services.AddScoped<CSRFCheckerMiddleware>();
        services.AddScoped<LFSAuthenticationMiddleware>();
        services.AddScoped<TokenOrCookieAuthenticationMiddleware>();
        services.AddScoped<CookieOnlyBasicAuthenticationMiddleware>();
        services.AddScoped<AccessCodeAuthenticationMiddleware>();
        services.AddAuthentication(options =>
        {
            options.DefaultForbidScheme = "forbidScheme";
            options.AddScheme<MyForbidHandler>("forbidScheme", "Handle Forbidden");
        });

        // Always running discord bot in the background (only runs if configured in the app settings)
        services.AddScoped<RevolutionaryDiscordBotService>();
        services.AddHostedService<BotServiceRunner>();
    }

    // This method gets called by the runtime. Use this method to configure the HTTP request pipeline.
    public void Configure(IApplicationBuilder app, IWebHostEnvironment env)
    {
        var logger = app.ApplicationServices.GetRequiredService<ILogger<Startup>>();

        if (env.IsDevelopment() && !string.IsNullOrEmpty(Configuration["IsActuallyTesting"]))
        {
            var isTesting = Convert.ToBoolean(Configuration["IsActuallyTesting"]);

            var deleteDb =
                Convert.ToBoolean(Environment.GetEnvironmentVariable("RECREATE_DB_IN_TESTING") ?? "false");

            if (isTesting && deleteDb)
            {
                logger.LogInformation("Recreating DB because in Testing environment with that enabled");

                var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                    .UseNpgsql(Configuration.GetConnectionString("WebApiConnection"))
                    .UseSnakeCaseNamingConvention()
                    .Options;

                var db = new ApplicationDbContext(options);
                db.Database.EnsureDeleted();
                db.Database.EnsureCreated();

                // TODO: seed some special data
            }
        }

        if (!string.IsNullOrEmpty(SharedStateRedisConnectionString))
            logger.LogInformation("Shared state redis is configured");

        var forwardedHeadersOptions = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        };
        forwardedHeadersOptions.KnownIPNetworks.Clear();
        forwardedHeadersOptions.KnownProxies.Clear();
        forwardedHeadersOptions.KnownProxies.Add(IPAddress.Loopback);
        forwardedHeadersOptions.KnownProxies.Add(IPAddress.IPv6Loopback);

        foreach (var proxy in Configuration.GetSection("ForwardedHeaders:KnownProxies").GetChildren())
        {
            if (IPAddress.TryParse(proxy.Value, out var address))
            {
                forwardedHeadersOptions.KnownProxies.Add(address);
            }
            else
            {
                throw new InvalidOperationException($"Invalid trusted proxy address in {proxy.Path}");
            }
        }

        app.UseForwardedHeaders(forwardedHeadersOptions);

#if !DEBUG
        if (!env.IsDevelopment() && !env.IsEnvironment("Testing") && !Configuration.GetValue<bool>("IsActuallyTesting"))
            app.UseHsts();
#endif

        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-Frame-Options"] = "DENY";
            if (context.Request.Path.StartsWithSegments("/private/wiki") ||
                context.Request.Path.StartsWithSegments("/edit/wiki/preview"))
            {
                context.Response.Headers.CacheControl = "private, no-store";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
            }

            await next();
        });

        if (!env.IsDevelopment())
        {
            // Response compression causes watch browser refresh middleware to fail to inject
            app.UseResponseCompression();
        }

        ApplyTranslationPageRemapping(app);

        // Serves the suggestions site on its own domain (when configured). This rewrites paths, so this needs to
        // be before routing and the path based authentication setup.
        app.UseMiddleware<SuggestionsHostMiddleware>();

        // Routing has to be initialised before the rate limiter is invoked
        app.UseRouting();

        app.UseMiddleware<LFSUserAgentMiddleware>();

        // Authentication to specific routes setup
        app.UseWhen(context => context.Request.Path.StartsWithSegments("/api/v1/lfs"),
            appBuilder => { appBuilder.UseMiddleware<LFSAuthenticationMiddleware>(); });

        app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"),
            appBuilder => { appBuilder.UseMiddleware<AccessCodeAuthenticationMiddleware>(); });

        app.UseWhen(context => context.Request.Path.StartsWithSegments("/hangfire"),
            appBuilder => { appBuilder.UseMiddleware<CookieOnlyBasicAuthenticationMiddleware>(); });

        app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"),
            appBuilder => { appBuilder.UseMiddleware<TokenOrCookieAuthenticationMiddleware>(); });

        app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"),
            appBuilder => { appBuilder.UseMiddleware<CSRFCheckerMiddleware>(); });

        // Auth for generated pages (non-API page gets)
        app.UseWhen(context => !context.Request.Path.StartsWithSegments("/api") &&
                !context.Request.Path.StartsWithSegments("/hangfire") &&
                !context.Request.Path.StartsWithSegments("/wiki"),
            appBuilder => { appBuilder.UseMiddleware<CookieOnlyBasicAuthenticationMiddleware>(); });

        // Enable our configured rate limiting options
        // This requires authentication to be already performed
        app.UseRateLimiter();

        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(60),
        });

        if (env.IsDevelopment())
        {
            // Visual Studio and VS Code no longer need this, but it is kept for other IDEs that may still use the
            // debug proxy
#pragma warning disable ASPDEPR011
            app.UseWebAssemblyDebugging();
#pragma warning restore ASPDEPR011
        }
        else
        {
            app.UseExceptionHandler("/Error");

            // Configure CORS?
        }

        // Files are only served in development, in production a reverse proxy needs to serve them
        if (env.IsDevelopment())
        {
            Console.WriteLine("Serving static files in development configuration");
            app.UseBlazorFrameworkFiles();
            app.UseStaticFiles();
        }

        app.UseOutputCache();

        app.UseHangfireDashboard("/hangfire", new DashboardOptions
        {
            Authorization =
            [
                new HangfireDashboardAuthorization(app.ApplicationServices
                    .GetRequiredService<ILogger<HangfireDashboardAuthorization>>()),
            ],
            DefaultRecordsPerPage = 50,
            FaviconPath = "/favicon.ico",
        });

        app.Use(async (context, next) =>
        {
            if (context.Request.Path == "/runnerConnection")
            {
                if (!context.WebSockets.IsWebSocketRequest)
                {
                    context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
                    return;
                }

                // TODO: should the connection multiplexer be only gotten from the service scope here?
                var handler = await RunnerConnectionHandler.HandleHttpConnection(context,
                    app.ApplicationServices.GetRequiredService<IServiceScopeFactory>(),
                    app.ApplicationServices.GetRequiredService<IConnectionMultiplexer>(),
                    new HttpContextMessageSocketFactory(context), true);

                if (handler != null)
                {
                    // I think we need to only close on application close here; otherwise we will cancel an
                    // existing socket
                    var lifetime = app.ApplicationServices.GetRequiredService<IHostApplicationLifetime>();

                    // Need to keep the handler alive until the connection is done, otherwise it will abruptly close
                    await handler.WaitUntilClosed(lifetime.ApplicationStopping);
                }
            }
            else
            {
                await next();
            }
        });

        app.UseEndpoints(endpoints =>
        {
            endpoints.MapRazorPages();
            endpoints.MapControllers();
            endpoints.MapHub<NotificationsHub>("/notifications");
            endpoints.MapHub<RunnerNotificationsHub>("/runnerNotifications");

            // Fallback to 404 for non-existent API routes
            endpoints.Map("/api/{*anything}", context =>
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            });

            // Fix for accessing these with ".something" as a URL suffix
            endpoints.MapFallbackToPage("/files/{*param}", "/_Host");
            endpoints.MapFallbackToPage("/lfs/{*param}", "/_Host");

            // For other routes the client side app loads, and then that displays the path not found
            endpoints.MapFallbackToPage("/_Host");
        });

        CheckCertificateExpiry(logger, Configuration, app.ApplicationServices);

        SetupDefaultJobs(Configuration.GetSection("Tasks:CronJobs"));

        // Early load the registration status
        app.ApplicationServices.GetRequiredService<IRegistrationStatus>();

        // Early load the redirect verification to check that BaseUrl is set
        app.ApplicationServices.GetRequiredService<RedirectVerifier>();
    }

    private static void CheckCertificateExpiry(ILogger<Startup> logger, IConfiguration configuration,
        IServiceProvider databaseServiceProvider)
    {
        if (string.IsNullOrEmpty(configuration["DataProtection:Certificate"]))
        {
            logger.LogWarning("No certificate to check expiry of");
            return;
        }

        var certificate = X509Certificate2.CreateFromPem(configuration["DataProtection:Certificate"]);

        var validity = certificate.NotAfter - DateTime.Now;

        if (validity.TotalDays > 365)
        {
            return;
        }

        logger.LogWarning("Data protection certificate is about to expire in {Days} days", validity.TotalDays);

        using var scope = databaseServiceProvider.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        database.LogEntries.Add(new LogEntry($"Data protection certificate will expire in {validity.TotalDays} days"));
        database.SaveChanges();
    }

    private static void AddJobHelper<T>(string? schedule)
        where T : class, IJob
    {
        // SKip adding the job if the schedule is unset for it (note that this probably leaves the old schedule
        // hanging around if it was configured at least once)
        if (string.IsNullOrEmpty(schedule))
            return;

        // If the server restarts very fast this can get locked in a crashing spiral due to
        // Hangfire.PostgreSql.PostgreSqlDistributedLockException
        // TODO: perhaps we should add a try catch here and just log the errors if there are any?
        // See: https://github.com/frankhommers/Hangfire.PostgreSql/issues/119
        // The ID here needs to match what it was previously automatically to not create duplicate jobs when deploying
        // to an existing instance
        RecurringJob.AddOrUpdate<T>($"{typeof(T).Name}.Execute", x => x.Execute(CancellationToken.None), schedule);
    }

    private void ApplyTranslationPageRemapping(IApplicationBuilder app)
    {
        var baseUrl = Configuration.GetBaseUrl();

        app.UseRewriter(new RewriteOptions()
            .AddRedirect("^translations/projects/thrive/thrive-game/([^/]+)/?$",
                new Uri(baseUrl, "translations/thrive/$1").ToString(), StatusCodes.Status301MovedPermanently)
            .AddRedirect("^translations/projects/thrive/thrive-launcher/([^/]+)/?$",
                new Uri(baseUrl, "translations/thrive-launcher/$1").ToString(),
                StatusCodes.Status301MovedPermanently));
    }

    private void SetupDefaultJobs(IConfigurationSection configurationSection)
    {
        RecurringJob.RemoveIfExists("CreateBackupJob.Execute");
        RecurringJob.RemoveIfExists("RunMarkedServerMaintenanceJob.Execute");
        RecurringJob.RemoveIfExists("ScheduleServerMaintenanceJob.Execute");
        RecurringJob.RemoveIfExists("TerminateLongStoppedServersJob.Execute");
        RecurringJob.RemoveIfExists("DetectLeftOnServersJob.Execute");
        RecurringJob.RemoveIfExists("DetectStuckServersJob.Execute");

        AddJobHelper<TwoFactorRecoveryJob>("*/5 * * * *");
        AddJobHelper<SessionCleanupJob>(configurationSection["SessionCleanupJob"]);
        AddJobHelper<RefreshPatronsJob>(configurationSection["RefreshPatrons"]);
        AddJobHelper<RefreshLFSProjectFileTreesJob>(configurationSection["RefreshLFSFileTrees"]);
        AddJobHelper<RefreshLFSObjectStatisticsJob>(configurationSection["RefreshLFSObjectStatistics"]);
        AddJobHelper<TimeoutInProgressClAsJob>(configurationSection["TimeoutInProgressCLAs"]);
        AddJobHelper<CancelStuckMultipartUploadsJob>(configurationSection["CancelStuckMultipartUploads"]);
        AddJobHelper<RemoveOldCompletedMultipartUploadsJob>(configurationSection["RemoveOldCompletedMultipartUploads"]);
        AddJobHelper<DeleteAbandonedInProgressCLASignaturesJob>(
            configurationSection["DeleteAbandonedInProgressCLASignatures"]);
        AddJobHelper<DeleteStackwalkToolResultsJob>(configurationSection["DeleteStackwalkToolResults"]);
        AddJobHelper<DeleteOldDisabledSymbolsJob>(configurationSection["DeleteOldDisabledSymbols"]);
        AddJobHelper<RefreshFeedsJob>(configurationSection["RefreshFeeds"]);
        AddJobHelper<CleanOldDevBuildsJob>(configurationSection["CleanOldDevBuilds"]);
        AddJobHelper<DeleteFailedItemVersionUploadsJob>(configurationSection["DeleteFailedItemVersionUploads"]);
        AddJobHelper<ItemMovedLocationClearJob>(configurationSection["ItemMovedLocationClear"]);
        AddJobHelper<CleanOldFileVersionsJob>(configurationSection["CleanOldFileVersions"]);
        AddJobHelper<PurgeOldDeletedFileVersionsJob>(configurationSection["PurgeOldDeletedFileVersions"]);
        AddJobHelper<PurgeOldDeletedFilesJob>(configurationSection["PurgeOldDeletedFiles"]);
        AddJobHelper<DeleteOldServerLogsJob>(configurationSection["DeleteOldServerLogs"]);
        AddJobHelper<DeleteOldActionLogsJob>(configurationSection["DeleteOldActionLogs"]);
        AddJobHelper<DeleteOldAdminActionLogsJob>(configurationSection["DeleteOldAdminActionLogs"]);
        AddJobHelper<DeleteOldBackupRunStatusesJob>(configurationSection["DeleteOldBackupRunStatuses"]);
        AddJobHelper<DeleteOldCIJobOutputJob>(configurationSection["DeleteOldCIJobOutput"]);
        AddJobHelper<DeleteOldCIBuildsJob>(configurationSection["DeleteOldCIBuilds"]);
        AddJobHelper<CleanOldPrecompiledObjectVersionsJob>(configurationSection["CleanOldPrecompiledObjectVersions"]);
        AddJobHelper<ClearPassedSuspensionTimes>(configurationSection["ClearPassedSuspensionTimes"]);
        AddJobHelper<CheckAllUserAutomaticGroups>(configurationSection["CheckAllUserAutomaticGroups"]);
        AddJobHelper<ResetDailyContributionsJob>(configurationSection["ResetDailyContributions"]);
        AddJobHelper<ResetDailyUploadQuotasJob>(configurationSection["ResetDailyUploadQuotas"]);
        AddJobHelper<FetchMailboxesJob>(configurationSection["FetchMailboxes"]);
        AddJobHelper<NotifyNewMailboxMessagesJob>(configurationSection["NotifyNewMailboxMessages"]);
        AddJobHelper<MaintainGitHubIssueStatusJob>(configurationSection["MaintainGitHubIssueStatus"]);
        AddJobHelper<DeleteOldPendingSignupsJob>(configurationSection["DeleteOldPendingSignups"]);
        AddJobHelper<DeleteExpiredDangerousRedeemableCodesJob>(
            configurationSection["DeleteExpiredDangerousRedeemableCodes"]);
        AddJobHelper<DigestUnreadNotificationsJob>(configurationSection["DigestUnreadNotifications"]);
        AddJobHelper<CheckTranslationQualityJob>(configurationSection["CheckTranslationQuality"]);
        AddJobHelper<RecountTranslationSuggestionScoresJob>(configurationSection["RecountTranslationSuggestionScores"]);
        AddJobHelper<PurgeDeletedTranslationResourcesJob>(configurationSection["PurgeDeletedTranslationResources"]);
        AddJobHelper<PurgeOldTranslationSuggestionsJob>(configurationSection["PurgeOldTranslationSuggestions"]);
        AddJobHelper<QueueDeletedMediaPurgeJob>(configurationSection["QueueDeletedMediaPurge"]);
        AddJobHelper<PurgeModerationUploadsJob>(configurationSection["PurgeModerationUploads"]);
        AddJobHelper<PurgeOldModerationRevisionsJob>(configurationSection["PurgeOldModerationRevisions"]);
        AddJobHelper<RecoverPendingModerationJob>(configurationSection["RecoverPendingModeration"]);
        AddJobHelper<ReportModerationQueueJob>(configurationSection["ReportModerationQueue"]);
        AddJobHelper<NotifyModerationQueueJob>(configurationSection["NotifyModerationQueue"]);
        AddJobHelper<ReportPendingDictionaryRequestsJob>(configurationSection["ReportPendingDictionaryRequests"]);
        AddJobHelper<ReportMissingWikiLinksJob>(configurationSection["ReportMissingWikiLinks"]);
        AddJobHelper<ReportSourceTranslationSuggestionsJob>(configurationSection["ReportSourceTranslationSuggestions"]);
        AddJobHelper<ScheduleTranslationPublishesJob>(configurationSection["ScheduleTranslationPublishes"]);
        AddJobHelper<MonitorTranslationPullRequestsJob>(configurationSection["MonitorTranslationPullRequests"]);
        AddJobHelper<ReconcileTranslationRepositoriesJob>(configurationSection["ReconcileTranslationRepositories"]);
        AddJobHelper<FetchCDNLogsJob>(configurationSection["FetchCDNLogs"]);
        AddJobHelper<AggregateCDNDailyStatsJob>(configurationSection["AggregateCDNDailyStats"]);
        AddJobHelper<DeleteOldCDNStatisticsJob>(configurationSection["DeleteOldCDNStatistics"]);
        AddJobHelper<UpdateSuggestionTrendingJob>(configurationSection["UpdateSuggestionTrending"]);
        AddJobHelper<DeleteOrphanedUserUploadsJob>(configurationSection["DeleteOrphanedUserUploads"]);

        BackgroundJob.Enqueue<CreateDefaultFoldersJob>(x => x.Execute(CancellationToken.None));
        BackgroundJob.Enqueue<RecountTranslationSuggestionScoresJob>(x => x.Execute(CancellationToken.None));
        BackgroundJob.Enqueue<RemoveAdminWithoutTwoFactorJob>(x => x.Execute(CancellationToken.None));

        // This is kept here if in the future more hashed fields are needed to be added, so this might be needed
        // in the future as well to update info in the db
        // BackgroundJob.Enqueue<QueueRecomputeHashIfNeededJob>(x => x.Execute(CancellationToken.None));
    }
}
