using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;
using MyBill.Application;
using MyBill.Domain;
using MyBill.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<MongoDbSettings>(builder.Configuration.GetSection("MongoDbSettings"));
builder.Services.AddSingleton<MongoStore>();
builder.Services.AddScoped<IPasswordHasher<AppUser>, PasswordHasher<AppUser>>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var jwt = builder.Configuration.GetSection("JwtSettings");
var key = Encoding.UTF8.GetBytes(jwt["Key"]!);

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

builder.Services.AddAuthorization();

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
    var group = app.MapGroup("/api/" + route).RequireAuthorization();

    group.MapGet("/", async (HttpContext ctx, MongoStore db) =>
        Results.Ok(await new TenantRepository<T>(db, collection).List(ResolveTenantId(ctx))));

    group.MapGet("/{id}", async (string id, HttpContext ctx, MongoStore db) =>
    {
        var item = await new TenantRepository<T>(db, collection).Get(ResolveTenantId(ctx), id);
        return item is null ? Results.NotFound() : Results.Ok(item);
    });

    group.MapPost("/", async (T entity, HttpContext ctx, MongoStore db) =>
    {
        if (ctx.User.IsInRole(Roles.Viewer))
            return Results.Forbid();

        var tenantId = ResolveTenantId(ctx);
        await new TenantRepository<T>(db, collection).Insert(entity, tenantId);
        await WriteAuditAsync(db, ctx, tenantId, "Create", typeof(T).Name, entity.Id);
        return Results.Created($"/api/{route}/{entity.Id}", entity);
    });

    group.MapPut("/{id}", async (string id, T entity, HttpContext ctx, MongoStore db) =>
    {
        if (ctx.User.IsInRole(Roles.Viewer))
            return Results.Forbid();

        var tenantId = ResolveTenantId(ctx);
        entity.Id = id;
        var repo = new TenantRepository<T>(db, collection);

        if (await repo.Get(tenantId, id) is null)
            return Results.NotFound();

        await repo.Replace(entity, tenantId);
        await WriteAuditAsync(db, ctx, tenantId, "Update", typeof(T).Name, id);
        return Results.NoContent();
    });

    group.MapDelete("/{id}", async (string id, HttpContext ctx, MongoStore db) =>
    {
        if (ctx.User.IsInRole(Roles.Viewer))
            return Results.Forbid();

        var tenantId = ResolveTenantId(ctx);
        await new TenantRepository<T>(db, collection).Delete(tenantId, id);
        await WriteAuditAsync(db, ctx, tenantId, "Delete", typeof(T).Name, id);
        return Results.NoContent();
    });
}

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", service = "MyBill API" }));

app.MapPost("/api/auth/login", async (LoginRequest req, MongoStore db, IPasswordHasher<AppUser> hasher) =>
{
    var normalizedEmail = req.Email.Trim().ToLowerInvariant();
    var user = await db.Collection<AppUser>("users")
        .Find(x => x.Email == normalizedEmail && x.IsActive)
        .FirstOrDefaultAsync();

    if (user is null || hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password) == PasswordVerificationResult.Failed)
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
        new Claim("display_name", user.DisplayName)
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
    return Results.Ok(new LoginResponse(jwtString, user.Role, user.TenantId, user.DisplayName));
});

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

    tenant.Code = tenant.Code.ToUpperInvariant();
    await db.Collection<Tenant>("tenants").InsertOneAsync(tenant);
    return Results.Created($"/api/tenants/{tenant.Id}", tenant);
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

app.MapPost("/api/tenants/switch", (TenantSwitchRequest req, HttpContext ctx) =>
    ctx.User.IsInRole(Roles.GlobalAdmin)
        ? Results.Ok(new { tenantId = req.TenantId })
        : Results.Forbid()).RequireAuthorization();

MapTenantCrud<Account>("accounts", "accounts");
MapTenantCrud<Party>("parties", "parties");
MapTenantCrud<Item>("items", "items");
MapTenantCrud<BusinessDocument>("documents", "documents");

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
    var tenantId = ResolveTenantId(ctx);
    var docs = db.Collection<BusinessDocument>("documents");
    var doc = await docs.Find(x => x.TenantId == tenantId && x.Id == id).FirstOrDefaultAsync();

    if (doc is null)
        return Results.NotFound();

    if (doc.Status != "Draft")
        return Results.Conflict(new { error = "Only draft documents can be posted." });

    if (doc.Lines.Count == 0 || doc.Total <= 0)
        return Results.BadRequest(new { error = "Document requires valid lines." });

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

    await db.Collection<JournalEntry>("journals").InsertOneAsync(journal);

    doc.Status = "Posted";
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
    var filter = ctx.User.IsInRole(Roles.GlobalAdmin)
        ? filterBuilder.Empty
        : filterBuilder.Eq(x => x.TenantId, ResolveTenantId(ctx));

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
    await SeedData.Run(store, hasher);
}

app.Run();