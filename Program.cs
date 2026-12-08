using Application.Abstractions.Interfaces;
using Application.Abstractions.Interfaces.Repository;
using Application.Abstractions.Interfaces.Services;
using Application.Services;
using Entities.Config;
using FileSignatures;
using FileSignatures.Formats;
using Infrastructure.FileStorage;
using Infrastructure.FirebaseDatabase;
using Infrastructure.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using System.Globalization;
using Infrastructure;
using LudenWebAPI;
using LudenWebAPI.Controllers;

// Form values use the same decimal point and ISO dates as JSON requests.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true).AddEnvironmentVariables();
var localDataDirectory = Environment.GetEnvironmentVariable("LUDEN_LOCAL_DATA_DIRECTORY")
    ?? Path.Combine(builder.Environment.ContentRootPath, ".local", "database");
if (!File.Exists(Path.Combine(localDataDirectory, "database.json")))
    throw new InvalidOperationException("Run Initialize-LocalData.ps1 to prepare the persistent local database.");
Environment.SetEnvironmentVariable("LUDEN_LOCAL_DATA_DIRECTORY", localDataDirectory);
var config = new Config();
builder.Configuration.Bind(config);
if (string.IsNullOrWhiteSpace(config.Jwt?.Key) || Encoding.UTF8.GetByteCount(config.Jwt.Key) < 32)
    throw new InvalidOperationException("Set Jwt__Key to a private random value of at least 32 bytes.");
builder.Services.AddSingleton(config);
builder.Services.AddSingleton<FirebaseService>();
builder.Services.AddScoped<Infrastructure.LocalCheckoutService>();
builder.Services.AddSingleton<StoreCatalog>();
builder.Services.AddSingleton<StoreOrders>();
builder.Services.AddHostedService<StorePaymentWorker>();
builder.Services.AddScoped<FirebaseRepository>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IBillRepository, BillRepository>();
builder.Services.AddScoped<IFileRepository, FileRepository>();
builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
builder.Services.AddScoped<IFavoriteRepository, FavoriteRepository>();
builder.Services.AddScoped(typeof(IGenericRepository<>), typeof(GenericRepository<>));
builder.Services.AddScoped<IAuthorizationService, AuthorizationService>();
builder.Services.AddScoped<ITokenService, BaseTokenService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IGoogleTokenValidator, GoogleTokenValidator>();
builder.Services.AddScoped<IBillService, BillService>();
builder.Services.AddScoped<IFileService, Application.Services.FileService>();
builder.Services.AddScoped<IPasswordHasher, Sha256PasswordHasher>();
builder.Services.AddScoped<IProductService, ProductService>();
builder.Services.AddScoped<IFavoriteService, FavoriteService>();
builder.Services.AddSingleton<IFileStorageService, FirebaseFileStorageService>();
builder.Services.AddSingleton<IFileFormatInspector>(new FileFormatInspector([new Png(), new Jpeg(), new Gif()]));
builder.Services.AddHttpClient();
builder.Services.AddHttpContextAccessor();
builder.Services.AddControllers().AddJsonOptions(options =>
    options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()))
    .ConfigureApiBehaviorOptions(options =>
    {
        var fallback = options.InvalidModelStateResponseFactory;
        options.InvalidModelStateResponseFactory = context => IsStoreRequest(context.HttpContext)
            ? new Microsoft.AspNetCore.Mvc.UnprocessableEntityObjectResult(
                StoreController.ErrorBody("invalid_request", "The request contains invalid fields."))
            : fallback(context);
    });
var allowedOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddPolicy("Frontend", policy =>
    policy.WithOrigins(allowedOrigins)
        .AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,
        ValidIssuer = config.Jwt.Issuer,
        ValidAudience = config.Jwt.Audience,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(config.Jwt.Key)),
        RoleClaimType = System.Security.Claims.ClaimTypes.Role
    };
});
builder.Services.AddAuthorization();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options => { options.EnableAnnotations(); options.CustomSchemaIds(type => type.FullName); });
var app = builder.Build();
app.Use(async (context, next) =>
{
    if (context.Request.Headers.Origin == "https://timbuhtuk.github.io")
        app.Logger.LogInformation("Pages request {Method} {Path} Origin={Origin} PrivateNetwork={PrivateNetwork}",
            context.Request.Method, context.Request.Path.Value, context.Request.Headers.Origin.ToString(),
            context.Request.Headers["Access-Control-Request-Private-Network"].ToString());
    await next();
});
app.UseExceptionHandler(error => error.Run(async context =>
{
    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
    const string message = "The data service is temporarily unavailable. Please retry.";
    await context.Response.WriteAsJsonAsync(IsStoreRequest(context)
        ? StoreController.ErrorBody("service_unavailable", message) : new { message });
}));
app.UseStatusCodePages(async status =>
{
    var context = status.HttpContext;
    if (!IsStoreRequest(context)) return;
    var (code, message) = context.Response.StatusCode switch
    {
        401 => ("unauthenticated", "Sign in to continue."),
        403 => ("forbidden", "You do not have permission for this action."),
        404 => ("not_found", "Resource not found."),
        _ => ("invalid_request", "The request could not be completed.")
    };
    await context.Response.WriteAsJsonAsync(StoreController.ErrorBody(code, message));
});
app.UseStaticFiles();
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
app.UseRouting();
app.Use(async (context, next) =>
{
    if (HttpMethods.IsOptions(context.Request.Method)
        && context.Request.Headers["Access-Control-Request-Private-Network"] == "true"
        && allowedOrigins.Contains(context.Request.Headers.Origin.ToString(), StringComparer.Ordinal))
        context.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
    await next();
});
app.UseCors("Frontend");
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", async (FirebaseService database) =>
{
    try { return await database.ReadLocalAsync(_ => Results.Ok(new { status = "ok" })); }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    {
        return Results.Json(StoreController.ErrorBody("service_unavailable", "The database is unavailable."), statusCode: 503);
    }
});
app.MapControllers();
app.Run();

static bool IsStoreRequest(HttpContext context) =>
    context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>()
        ?.ControllerTypeInfo.AsType() == typeof(StoreController);
