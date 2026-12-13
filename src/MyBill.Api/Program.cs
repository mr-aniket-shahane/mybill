using System.IdentityModel.Tokens.Jwt;
using System.Net.Mail;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;
using MongoDB.Bson;
using MyBill.Application;
using MyBill.Domain;
using MyBill.Infrastructure;

var resetAdmin = args.Contains("--reset-development-admin", StringComparer.Ordinal);
var builder = WebApplication.CreateBuilder(args.Where(arg => arg != "--reset-development-admin").ToArray());

if (resetAdmin)
{
    await DevelopmentAdminReset.RunAsync(builder.Environment, builder.Configuration);
    return;
}

builder.Services.Configure<MongoDbSettings>(builder.Configuration.GetSection("MongoDbSettings"));
builder.Services.AddSingleton<MongoStore>();
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var jwt = builder.Configuration.GetSection("JwtSettings");
var signingKeyText = jwt["Key"];
var mongoConnection = builder.Configuration["MongoDbSettings:ConnectionString"];
if (string.IsNullOrWhiteSpace(mongoConnection))
    throw new InvalidOperationException("MongoDbSettings:ConnectionString must be configured through User Secrets or an environment variable.");
if (string.IsNullOrWhiteSpace(signingKeyText) || Encoding.UTF8.GetByteCount(signingKeyText) < 64)
    throw new InvalidOperationException("JwtSettings:Key must be at least 64 bytes and configured through User Secrets or an environment variable.");
var key = Encoding.UTF8.GetBytes(signingKeyText);

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt["Issuer"],
            ValidateAudience = true,
            ValidAudience = jwt["Audience"],
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(key),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.DefaultPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser().RequireRole(Roles.Staff).Build();
    options.AddPolicy("Staff", policy => policy.RequireAuthenticatedUser().RequireRole(Roles.Staff));
    options.AddPolicy("CompanyRecords", policy => policy.RequireAuthenticatedUser().RequireRole(Roles.All));
});

builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
    p.WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [])
     .AllowAnyHeader()
     .AllowAnyMethod()
     .AllowCredentials()));

var app = builder.Build();

app.UseCors();
app.UseAuthentication();

app.Use(async (ctx, next) =>
{
    if (ctx.User.Identity?.IsAuthenticated == true)
    {
        var role = ctx.User.FindFirst(ClaimTypes.Role)?.Value;
        var claimTenantId = ctx.User.FindFirst("tenant_id")?.Value;
        var userId = ctx.User.FindFirst("user_id")?.Value;
        var db = ctx.RequestServices.GetRequiredService<MongoStore>();
        var user = string.IsNullOrEmpty(userId) ? null : await db.Collection<AppUser>("users")
            .Find(x => x.Id == userId).FirstOrDefaultAsync();
        if (!IdentitySession.Matches(ctx.User, user))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        var requestedTenantId = ctx.Request.Headers["X-Tenant-Id"].FirstOrDefault();

        if (role != Roles.GlobalAdmin &&
            !string.IsNullOrEmpty(requestedTenantId) &&
            requestedTenantId != claimTenantId)
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new { error = "Tenant mismatch." });
            return;
        }

        ctx.Items["TenantId"] = role == Roles.GlobalAdmin
            ? (requestedTenantId ?? claimTenantId)
            : claimTenantId;

        var tenantId = ctx.Items["TenantId"]?.ToString();
        var globalPlatformRequest = role == Roles.GlobalAdmin &&
            (ctx.Request.Path.StartsWithSegments("/api/tenants") || ctx.Request.Path.Equals("/api/auth/change-password"));
        if ((role != Roles.GlobalAdmin && string.IsNullOrEmpty(tenantId)) ||
            (!globalPlatformRequest && !string.IsNullOrEmpty(tenantId) && !await db.Collection<Tenant>("tenants")
                .Find(x => x.Id == tenantId && x.Status == "Active").AnyAsync()))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new { error = "Company is inactive or unavailable." });
            return;
        }
    }

    await next();
});

app.UseAuthorization();
app.UseSwagger();
app.UseSwaggerUI();

static string ResolveTenantId(HttpContext ctx)
{
    if (ctx.User.IsInRole(Roles.GlobalAdmin))
    {
        var selected = ctx.Items["TenantId"]?.ToString();
        return !string.IsNullOrWhiteSpace(selected)
            ? selected
            : throw new InvalidOperationException("GlobalAdmin must select a tenant for tenant-scoped operations.");
    }

    return ctx.User.FindFirst("tenant_id")?.Value ?? throw new UnauthorizedAccessException();
}

static Task WriteAuditAsync(MongoStore db, HttpContext ctx, string tenantId, string action, string entityType, string entityId) =>
    db.Collection<AuditEntry>("auditLogs").InsertOneAsync(new AuditEntry
    {
        TenantId = tenantId,
        Actor = ctx.User.Identity?.Name ?? "system",
        Action = action,
        EntityType = entityType,
        EntityId = entityId
    });

void MapTenantCrud<T>(string route, string collection) where T : TenantDocument
{
    var group = app.MapGroup("/api/" + route);

    group.MapGet("/", async (HttpContext ctx, MongoStore db) =>
        Results.Ok(await new TenantRepository<T>(db, collection).List(ResolveTenantId(ctx))))
        .RequireAuthorization(collection is "parties" or "documents" ? "CompanyRecords" : "Staff");

    group.MapGet("/{id}", async (string id, HttpContext ctx, MongoStore db) =>
    {
        var item = await new TenantRepository<T>(db, collection).Get(ResolveTenantId(ctx), id);
        return item is null ? Results.NotFound() : Results.Ok(item);
    }).RequireAuthorization(collection is "parties" or "documents" ? "CompanyRecords" : "Staff");

    group.MapPost("/", async (T entity, HttpContext ctx, MongoStore db) =>
    {
        if (ctx.User.IsInRole(Roles.Viewer))
            return Results.Forbid();

        var tenantId = ResolveTenantId(ctx);
        var validationError = await ValidateEntryAsync(entity, tenantId, db);
        if (validationError is not null)
            return Results.BadRequest(new { error = validationError });
        entity.Id = ObjectId.GenerateNewId().ToString();
        entity.CreatedAtUtc = entity.UpdatedAtUtc = DateTime.UtcNow;
        if (entity is Account newAccount) newAccount.IsSystem = false;
        if (entity is BusinessDocument newDocument)
        {
            newDocument.Status = "Draft";
            newDocument.PostingKey = null;
            newDocument.PostedAtUtc = null;
            newDocument.PaidAmount = 0;
        }
        await new TenantRepository<T>(db, collection).Insert(entity, tenantId);
        await WriteAuditAsync(db, ctx, tenantId, "Create", typeof(T).Name, entity.Id);
        return Results.Created($"/api/{route}/{entity.Id}", entity);
    }).RequireAuthorization();

    group.MapPut("/{id}", async (string id, T entity, HttpContext ctx, MongoStore db) =>
    {
        if (ctx.User.IsInRole(Roles.Viewer))
            return Results.Forbid();

        var tenantId = ResolveTenantId(ctx);
        entity.Id = id;
        var repo = new TenantRepository<T>(db, collection);

        var existing = await repo.Get(tenantId, id);
        if (existing is null)
            return Results.NotFound();
        if (existing is Account { IsSystem: true })
            return Results.BadRequest(new { error = "System accounts cannot be edited." });
        if (entity is BusinessDocument)
            return Results.BadRequest(new { error = "Document editing is not yet available." });
        var validationError = await ValidateEntryAsync(entity, tenantId, db);
        if (validationError is not null)
            return Results.BadRequest(new { error = validationError });
        entity.CreatedAtUtc = existing.CreatedAtUtc;
        if (entity is Account account) account.IsSystem = false;

        await repo.Replace(entity, tenantId);
        await WriteAuditAsync(db, ctx, tenantId, "Update", typeof(T).Name, id);
        return Results.NoContent();
    }).RequireAuthorization();

    group.MapDelete("/{id}", async (string id, HttpContext ctx, MongoStore db) =>
    {
        if (ctx.User.IsInRole(Roles.Viewer))
            return Results.Forbid();

        var tenantId = ResolveTenantId(ctx);
        await new TenantRepository<T>(db, collection).Delete(tenantId, id);
        await WriteAuditAsync(db, ctx, tenantId, "Delete", typeof(T).Name, id);
        return Results.NoContent();
    }).RequireAuthorization();
}

static async Task<string?> ValidateEntryAsync<T>(T entity, string tenantId, MongoStore db) where T : TenantDocument
{
    if (entity is Account account && (string.IsNullOrWhiteSpace(account.Code) || string.IsNullOrWhiteSpace(account.Name) || string.IsNullOrWhiteSpace(account.Type)))
        return "Account code, name and type are required.";
    if (entity is Party party && (string.IsNullOrWhiteSpace(party.Name) || party.Kind is not ("Customer" or "Supplier" or "Both") || party.CreditLimit < 0))
        return "Enter a party name, valid type and non-negative credit limit.";
    if (entity is Item item && (string.IsNullOrWhiteSpace(item.Sku) || string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.Unit) || item.TaxRate is < 0 or > 100 || item.UnitCost < 0 || item.ReorderLevel < 0))
        return "Enter an item code, name, unit and valid non-negative values.";
    if (entity is BusinessDocument document)
    {
        if (string.IsNullOrWhiteSpace(document.Number) || document.Kind is not ("Quotation" or "SalesInvoice" or "PurchaseBill") ||
            document.Lines is null || document.Lines.Count == 0 ||
            document.Lines.Any(x => x is null || string.IsNullOrWhiteSpace(x.ItemId) || x.Quantity <= 0 || x.Rate < 0 || x.DiscountPercent is < 0 or > 100 || x.TaxRate is < 0 or > 100))
            return "Enter a document number, party and valid lines.";
        if (!await db.Collection<Party>("parties").Find(x => x.TenantId == tenantId && x.Id == document.PartyId).AnyAsync())
            return "The selected party does not exist in this company.";
        var itemIds = document.Lines.Select(x => x.ItemId).Distinct().ToList();
        var count = await db.Collection<Item>("items").CountDocumentsAsync(x => x.TenantId == tenantId && itemIds.Contains(x.Id));
        if (count != itemIds.Count) return "One or more items do not exist in this company.";
    }
    return null;
}

app.MapGet("/api/health", async (MongoStore db, CancellationToken cancellationToken) =>
{
    try
    {
        await db.PingAsync(cancellationToken);
        return Results.Ok(new { status = "ok", service = "MyBill API", database = "connected" });
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "MongoDB health check failed");
        return Results.Json(new { status = "degraded", service = "MyBill API", database = "unavailable" }, statusCode: 503);
    }
});

app.MapPost("/api/auth/login", async (LoginRequest req, MongoStore db, IPasswordHasher<AppUser> hasher) =>
{
    if (string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrEmpty(req.Password))
        return Results.Unauthorized();
    var normalizedEmail = req.Email.Trim().ToLowerInvariant();
    var user = await db.Collection<AppUser>("users")
        .Find(x => x.Email == normalizedEmail && x.IsActive)
        .FirstOrDefaultAsync();

    if (user is null || !Roles.All.Contains(user.Role) ||
        hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
        return Results.Unauthorized();

    if (user.Role != Roles.GlobalAdmin)
    {
        var activeTenant = await db.Collection<Tenant>("tenants")
            .Find(x => x.Id == user.TenantId && x.Status == "Active")
            .FirstOrDefaultAsync();

        if (activeTenant is null)
            return Results.Unauthorized();
    }

    var claims = new[]
    {
        new Claim(ClaimTypes.Name, user.Email),
        new Claim(ClaimTypes.Role, user.Role),
        new Claim("tenant_id", user.TenantId),
        new Claim("display_name", user.DisplayName),
        new Claim("user_id", user.Id),
        new Claim("security_stamp", user.SecurityStamp)
    };

    var signingKey = new SymmetricSecurityKey(key);
    var creds = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256);
    var expires = DateTime.UtcNow.AddMinutes(double.Parse(jwt["ExpiryMinutes"] ?? "480"));

    var token = new JwtSecurityToken(
        issuer: jwt["Issuer"],
        audience: jwt["Audience"],
        claims: claims,
        expires: expires,
        signingCredentials: creds);

    var jwtString = new JwtSecurityTokenHandler().WriteToken(token);
    await db.Collection<AuditEntry>("auditLogs").InsertOneAsync(new AuditEntry
    {
        TenantId = user.TenantId,
        Actor = user.Email,
        Action = "Login",
        EntityType = "AppUser",
        EntityId = user.Id,
        Detail = "JWT login successful"
    });
    return Results.Ok(new LoginResponse(jwtString, user.Role, user.TenantId, user.DisplayName));
});

app.MapPost("/api/auth/change-password", async (ChangePasswordRequest req, HttpContext ctx, MongoStore db, IPasswordHasher<AppUser> hasher) =>
{
    if (string.IsNullOrEmpty(req.CurrentPassword) || !ValidPassword(req.NewPassword))
        return Results.BadRequest(new { error = "Enter the current password and a new password of 12 to 256 characters." });
    var id = ctx.User.FindFirst("user_id")!.Value;
    var users = db.Collection<AppUser>("users");
    var user = await users.Find(x => x.Id == id && x.IsActive).FirstOrDefaultAsync();
    if (user is null || hasher.VerifyHashedPassword(user, user.PasswordHash, req.CurrentPassword) == PasswordVerificationResult.Failed)
        return Results.BadRequest(new { error = "Current password is incorrect." });
    var filters = Builders<AppUser>.Filter;
    var stampFilter = user.SecurityStamp.Length == 0
        ? filters.Or(filters.Eq(x => x.SecurityStamp, ""), filters.Exists(x => x.SecurityStamp, false))
        : filters.Eq(x => x.SecurityStamp, user.SecurityStamp);
    var result = await users.UpdateOneAsync(
        filters.And(filters.Eq(x => x.Id, id), filters.Eq(x => x.IsActive, true),
            filters.Eq(x => x.PasswordHash, user.PasswordHash), stampFilter),
        Builders<AppUser>.Update.Set(x => x.PasswordHash, hasher.HashPassword(user, req.NewPassword!))
            .Set(x => x.SecurityStamp, Guid.NewGuid().ToString("N")));
    if (result.MatchedCount == 0) return Results.Conflict(new { error = "Account changed; sign in and try again." });
    await WriteAuditAsync(db, ctx, user.TenantId, "ChangePassword", "AppUser", id);
    return Results.NoContent();
}).RequireAuthorization("CompanyRecords");

app.MapGet("/api/tenants", async (HttpContext ctx, MongoStore db) =>
{
    if (!ctx.User.IsInRole(Roles.GlobalAdmin))
        return Results.Forbid();

    var tenants = await db.Collection<Tenant>("tenants").Find(_ => true).ToListAsync();
    return Results.Ok(tenants);
}).RequireAuthorization();

app.MapPost("/api/tenants", async (Tenant tenant, HttpContext ctx, MongoStore db) =>
{
    if (!ctx.User.IsInRole(Roles.GlobalAdmin))
        return Results.Forbid();

    var code = tenant.Code?.Trim().ToUpperInvariant();
    var name = tenant.Name?.Trim();
    if (string.IsNullOrWhiteSpace(code) || code.Length > 20 ||
        !code.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
        string.IsNullOrWhiteSpace(name) || name.Length > 150)
        return Results.BadRequest(new { error = "Enter a company name and an alphanumeric code (hyphens allowed, maximum 20 characters)." });

    var created = new Tenant { Code = code, Name = name };
    try
    {
        await db.Collection<Tenant>("tenants").InsertOneAsync(created);
    }
    catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
    {
        return Results.Conflict(new { error = "A company with this code already exists." });
    }
    await WriteAuditAsync(db, ctx, created.Id, "Create", "Tenant", created.Id);
    return Results.Created($"/api/tenants/{created.Id}", created);
}).RequireAuthorization();

app.MapPatch("/api/tenants/{id}/status", async (string id, string status, HttpContext ctx, MongoStore db) =>
{
    if (!ctx.User.IsInRole(Roles.GlobalAdmin))
        return Results.Forbid();

    if (status is not ("Active" or "Suspended"))
        return Results.BadRequest();

    var update = Builders<Tenant>.Update.Set(x => x.Status, status);
    var result = await db.Collection<Tenant>("tenants").UpdateOneAsync(x => x.Id == id, update);
    return result.ModifiedCount == 0 ? Results.NotFound() : Results.Ok();
}).RequireAuthorization();

app.MapPost("/api/tenants/switch", async (TenantSwitchRequest req, HttpContext ctx, MongoStore db) =>
{
    if (!ctx.User.IsInRole(Roles.GlobalAdmin))
        return Results.Forbid();

    var tenant = await db.Collection<Tenant>("tenants")
        .Find(x => x.Id == req.TenantId && x.Status == "Active")
        .FirstOrDefaultAsync();
    if (tenant is null)
        return Results.NotFound(new { error = "Tenant does not exist or is inactive." });

    await WriteAuditAsync(db, ctx, tenant.Id, "SwitchTenant", "Tenant", tenant.Id);
    return Results.Ok(new { tenantId = tenant.Id, tenantCode = tenant.Code, tenantName = tenant.Name });
}).RequireAuthorization();

app.MapGet("/api/users", async (HttpContext ctx, MongoStore db) =>
{
    if (!ctx.User.IsInRole(Roles.GlobalAdmin) && !ctx.User.IsInRole(Roles.TenantAdmin))
        return Results.Forbid();
    var tenantId = ResolveTenantId(ctx);
    var users = await db.Collection<AppUser>("users")
        .Find(x => x.TenantId == tenantId && x.Role != Roles.GlobalAdmin)
        .ToListAsync();
    return Results.Ok(users.Select(x => new { x.Id, x.Email, x.DisplayName, x.Role, x.PartyId, x.IsActive }));
}).RequireAuthorization();

app.MapPost("/api/users", async (CreateUserRequest req, HttpContext ctx, MongoStore db, IPasswordHasher<AppUser> hasher) =>
{
    if (!ctx.User.IsInRole(Roles.GlobalAdmin) && !ctx.User.IsInRole(Roles.TenantAdmin))
        return Results.Forbid();
    var tenantId = ResolveTenantId(ctx);
    var email = req.Email?.Trim().ToLowerInvariant();
    var name = req.DisplayName?.Trim();
    if (string.IsNullOrEmpty(email) || email.Length > 254 ||
        !MailAddress.TryCreate(email, out var address) || address.Address != email ||
        string.IsNullOrEmpty(name) || name.Length > 150 ||
        req.Role is null || req.Role == Roles.GlobalAdmin || !Roles.All.Contains(req.Role) ||
        !ValidPassword(req.Password))
        return Results.BadRequest(new { error = "Enter a valid email, name, role and password of 12 to 256 characters." });
    if (req.Role == Roles.Party)
    {
        if (string.IsNullOrWhiteSpace(req.PartyId) ||
            !await db.Collection<Party>("parties").Find(x => x.TenantId == tenantId && x.Id == req.PartyId).AnyAsync())
            return Results.BadRequest(new { error = "Select a party in this company." });
    }
    else if (!string.IsNullOrEmpty(req.PartyId))
        return Results.BadRequest(new { error = "Only party users can be linked to a party." });

    var user = new AppUser
    {
        Email = email, DisplayName = name, Role = req.Role, TenantId = tenantId,
        PartyId = req.Role == Roles.Party ? req.PartyId! : "", SecurityStamp = Guid.NewGuid().ToString("N")
    };
    user.PasswordHash = hasher.HashPassword(user, req.Password!);
    try { await db.Collection<AppUser>("users").InsertOneAsync(user); }
    catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
    { return Results.Conflict(new { error = "An account with this email already exists." }); }
    await WriteAuditAsync(db, ctx, tenantId, "Create", "AppUser", user.Id);
    return Results.Created($"/api/users/{user.Id}", new { user.Id, user.Email, user.DisplayName, user.Role, user.PartyId, user.IsActive });
}).RequireAuthorization();

app.MapPut("/api/users/{id}/status", async (string id, UserStatusRequest req, HttpContext ctx, MongoStore db) =>
{
    if (!ctx.User.IsInRole(Roles.GlobalAdmin) && !ctx.User.IsInRole(Roles.TenantAdmin))
        return Results.Forbid();
    if (id == ctx.User.FindFirst("user_id")?.Value)
        return Results.BadRequest(new { error = "You cannot change your own account status." });
    if (req.IsActive is null)
        return Results.BadRequest(new { error = "Provide an active status." });
    var tenantId = ResolveTenantId(ctx);
    var result = await db.Collection<AppUser>("users").UpdateOneAsync(
        x => x.Id == id && x.TenantId == tenantId && x.Role != Roles.GlobalAdmin,
        Builders<AppUser>.Update.Set(x => x.IsActive, req.IsActive.Value).Set(x => x.SecurityStamp, Guid.NewGuid().ToString("N")));
    if (result.MatchedCount == 0) return Results.NotFound();
    await WriteAuditAsync(db, ctx, tenantId, req.IsActive.Value ? "Activate" : "Deactivate", "AppUser", id);
    return Results.NoContent();
}).RequireAuthorization();

app.MapPut("/api/users/{id}/password", async (string id, ResetUserPasswordRequest req, HttpContext ctx, MongoStore db, IPasswordHasher<AppUser> hasher) =>
{
    if (!ctx.User.IsInRole(Roles.GlobalAdmin) && !ctx.User.IsInRole(Roles.TenantAdmin))
        return Results.Forbid();
    if (id == ctx.User.FindFirst("user_id")?.Value)
        return Results.BadRequest(new { error = "An administrator cannot reset their own password here." });
    if (!ValidPassword(req.Password))
        return Results.BadRequest(new { error = "Password must contain 12 to 256 characters." });
    var tenantId = ResolveTenantId(ctx);
    var users = db.Collection<AppUser>("users");
    var user = await users.Find(x => x.Id == id && x.TenantId == tenantId && x.Role != Roles.GlobalAdmin).FirstOrDefaultAsync();
    if (user is null) return Results.NotFound();
    var result = await users.UpdateOneAsync(x => x.Id == id && x.TenantId == tenantId && x.Role != Roles.GlobalAdmin,
        Builders<AppUser>.Update.Set(x => x.PasswordHash, hasher.HashPassword(user, req.Password!))
            .Set(x => x.SecurityStamp, Guid.NewGuid().ToString("N")));
    if (result.MatchedCount == 0) return Results.NotFound();
    await WriteAuditAsync(db, ctx, tenantId, "ResetPassword", "AppUser", id);
    return Results.NoContent();
}).RequireAuthorization();

static bool ValidPassword(string? password) =>
    !string.IsNullOrWhiteSpace(password) && password.Length is >= 12 and <= 256;

MapTenantCrud<Account>("accounts", "accounts");
MapTenantCrud<Party>("parties", "parties");
MapTenantCrud<Item>("items", "items");
MapTenantCrud<BusinessDocument>("documents", "documents");

app.MapPost("/api/documents/allocate-number", async (AllocateNumberRequest req, HttpContext ctx, MongoStore db) =>
{
    if (ctx.User.IsInRole(Roles.Viewer))
        return Results.Forbid();

    var tenantId = ResolveTenantId(ctx);
    var tenant = await db.Collection<Tenant>("tenants").Find(x => x.Id == tenantId).FirstOrDefaultAsync();
    if (tenant is null)
        return Results.NotFound(new { error = "Tenant not found." });

    var now = DateTime.UtcNow;
    var fiscalYear = now.Month >= 4
        ? $"{now.Year}-{(now.Year + 1).ToString()[^2..]}"
        : $"{now.Year - 1}-{now.Year.ToString()[^2..]}";
    var prefix = $"{tenant.Code}/{req.DocumentCode}/{fiscalYear}";
    var sequenceCollection = db.Collection<NumberSequence>("sequences");
    var sequence = await sequenceCollection.FindOneAndUpdateAsync(
        x => x.TenantId == tenantId && x.Prefix == prefix,
        Builders<NumberSequence>.Update.Inc(x => x.Value, 1).SetOnInsert(x => x.TenantId, tenantId).SetOnInsert(x => x.Prefix, prefix).SetOnInsert(x => x.Id, ObjectId.GenerateNewId().ToString()).Set(x => x.UpdatedAtUtc, now),
        new FindOneAndUpdateOptions<NumberSequence> { IsUpsert = true, ReturnDocument = ReturnDocument.After });
    return Results.Ok(new { number = $"{prefix}/{sequence.Value.ToString("0000")}", fiscalYear, prefix });
}).RequireAuthorization();

app.MapGet("/api/stock", async (HttpContext ctx, MongoStore db) =>
{
    var tenantId = ResolveTenantId(ctx);
    var entries = await db.Collection<StockEntry>("stockEntries")
        .Find(x => x.TenantId == tenantId)
        .SortByDescending(x => x.CreatedAtUtc)
        .ToListAsync();
    return Results.Ok(entries);
}).RequireAuthorization();

app.MapGet("/api/journals", async (HttpContext ctx, MongoStore db) =>
{
    var tenantId = ResolveTenantId(ctx);
    var entries = await db.Collection<JournalEntry>("journals")
        .Find(x => x.TenantId == tenantId)
        .SortByDescending(x => x.EntryDate)
        .ToListAsync();
    return Results.Ok(entries);
}).RequireAuthorization();

app.MapGet("/api/reports/trial-balance", async (HttpContext ctx, MongoStore db) =>
{
    var tenantId = ResolveTenantId(ctx);
    var journals = await db.Collection<JournalEntry>("journals")
        .Find(x => x.TenantId == tenantId)
        .ToListAsync();

    var trialBalance = journals
        .SelectMany(x => x.Lines)
        .GroupBy(x => new { x.AccountId, x.AccountName })
        .Select(g => new
        {
            g.Key.AccountId,
            g.Key.AccountName,
            Debit = g.Sum(x => x.Debit),
            Credit = g.Sum(x => x.Credit),
            Balance = g.Sum(x => x.Debit - x.Credit)
        });

    return Results.Ok(trialBalance);
}).RequireAuthorization();

app.MapPost("/api/documents/{id}/post", async (string id, HttpContext ctx, MongoStore db) =>
{
    if (ctx.User.IsInRole(Roles.Viewer) || ctx.User.IsInRole(Roles.StoreInventory))
        return Results.Forbid();
    var tenantId = ResolveTenantId(ctx);
    var docs = db.Collection<BusinessDocument>("documents");
    var doc = await docs.Find(x => x.TenantId == tenantId && x.Id == id).FirstOrDefaultAsync();

    if (doc is null)
        return Results.NotFound();

    if (doc.Status != "Draft")
        return Results.Conflict(new { error = "Only draft documents can be posted." });

    if (doc.Lines.Count == 0 || doc.Total <= 0)
        return Results.BadRequest(new { error = "Document requires valid lines." });

    var existingJournal = await db.Collection<JournalEntry>("journals")
        .Find(x => x.TenantId == tenantId && x.SourceDocumentId == id)
        .FirstOrDefaultAsync();
    if (existingJournal is not null)
        return Results.Conflict(new { error = "Document is already posted.", journalId = existingJournal.Id });

    var accounts = await db.Collection<Account>("accounts")
        .Find(x => x.TenantId == tenantId)
        .ToListAsync();

    var arAccount = accounts.First(x => x.Code == "1100");
    var salesAccount = accounts.First(x => x.Code == "4000");
    var taxAccount = accounts.First(x => x.Code == "2100");

    var journal = new JournalEntry
    {
        TenantId = tenantId,
        SourceDocumentId = id,
        VoucherNumber = doc.Number,
        Lines =
        [
            new() { AccountId = arAccount.Id, AccountName = "Accounts Receivable", Debit = doc.Total },
            new() { AccountId = salesAccount.Id, AccountName = "Sales", Credit = doc.Subtotal }
        ]
    };

    if (doc.TaxTotal > 0)
    {
        journal.Lines.Add(new()
        {
            AccountId = taxAccount.Id,
            AccountName = "Output GST",
            Credit = doc.TaxTotal
        });
    }

    if (journal.Debits != journal.Credits)
        return Results.Problem("Journal is not balanced.");

    if (doc.Kind == "SalesInvoice")
    {
        foreach (var line in doc.Lines)
        {
            var movements = await db.Collection<StockEntry>("stockEntries")
                .Find(x => x.TenantId == tenantId && x.ItemId == line.ItemId)
                .ToListAsync();
            var available = movements.Sum(x => x.QuantityDelta);
            if (available < line.Quantity)
                return Results.BadRequest(new { error = "Insufficient stock.", itemId = line.ItemId, available });
        }
    }

    await db.Collection<JournalEntry>("journals").InsertOneAsync(journal);

    doc.Status = "Posted";
    doc.PostedAtUtc = DateTime.UtcNow;
    doc.PostingKey = $"POST-{tenantId}-{id}";
    await docs.ReplaceOneAsync(x => x.TenantId == tenantId && x.Id == id, doc);

    foreach (var line in doc.Lines)
    {
        var isSale = doc.Kind == "SalesInvoice";
        var movement = new StockEntry
        {
            TenantId = tenantId,
            ItemId = line.ItemId,
            MovementType = isSale ? "Sale" : "Purchase",
            QuantityDelta = isSale ? -line.Quantity : line.Quantity,
            UnitCost = line.Rate,
            ReferenceDocumentId = id,
            ReferenceNumber = doc.Number
        };
        await db.Collection<StockEntry>("stockEntries").InsertOneAsync(movement);
    }

    await WriteAuditAsync(db, ctx, tenantId, "Post", doc.Kind, id);
    return Results.Ok(new { document = doc, journal });
}).RequireAuthorization();

app.MapGet("/api/audit", async (HttpContext ctx, MongoStore db) =>
{
    var filterBuilder = Builders<AuditEntry>.Filter;
    var filter = filterBuilder.Eq(x => x.TenantId, ResolveTenantId(ctx));

    var logs = await db.Collection<AuditEntry>("auditLogs")
        .Find(filter)
        .SortByDescending(x => x.CreatedAtUtc)
        .Limit(1000)
        .ToListAsync();

    return Results.Ok(logs);
}).RequireAuthorization();

using (var scope = app.Services.CreateScope())
{
    var store = scope.ServiceProvider.GetRequiredService<MongoStore>();
    var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<AppUser>>();
    await store.EnsureIndexes();
    await SeedData.Run(store, hasher, app.Configuration["MyBill:DevelopmentAdminPassword"]);
}

app.Run();

internal sealed record CreateUserRequest(string? Email, string? DisplayName, string? Role, string? Password, string? PartyId);
internal sealed record UserStatusRequest(bool? IsActive);
internal sealed record ResetUserPasswordRequest(string? Password);
internal sealed record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);