using MongoDB.Driver; using MongoDB.Bson; using MyBill.Domain; using Microsoft.Extensions.Options;
namespace MyBill.Infrastructure;
public sealed class MongoDbSettings
{
    public string ConnectionString { get; set; } = string.Empty;
    public string DatabaseName { get; set; } = "MyBill";
}
public sealed class MongoStore
{
    readonly IMongoDatabase db;
    public MongoStore(IOptions<MongoDbSettings> o)
    {
        if (string.IsNullOrWhiteSpace(o.Value.ConnectionString))
            throw new InvalidOperationException("MongoDB connection string is not configured.");
        db = new MongoClient(o.Value.ConnectionString).GetDatabase(o.Value.DatabaseName);
    }
    public IMongoCollection<T> Collection<T>(string name) => db.GetCollection<T>(name);
    public async Task PingAsync(CancellationToken cancellationToken = default) =>
        await db.RunCommandAsync((Command<BsonDocument>)new BsonDocument("ping", 1), cancellationToken: cancellationToken);
    public async Task EnsureIndexes()
    {
        foreach (var name in new[] { "accounts", "parties", "items", "documents", "stockEntries", "journals", "auditLogs", "sequences" })
        {
            var collection = db.GetCollection<BsonDocument>(name);
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
                Builders<BsonDocument>.IndexKeys.Ascending("TenantId").Ascending("CreatedAtUtc")));
        }

        await db.GetCollection<BsonDocument>("documents").Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("TenantId").Ascending("Number"), new CreateIndexOptions { Unique = true }));
        await db.GetCollection<BsonDocument>("sequences").Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("TenantId").Ascending("Prefix"), new CreateIndexOptions { Unique = true }));
        await db.GetCollection<BsonDocument>("stockEntries").Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("TenantId").Ascending("ItemId").Descending("CreatedAtUtc")));
        await db.GetCollection<BsonDocument>("journals").Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
            Builders<BsonDocument>.IndexKeys.Ascending("TenantId").Ascending("SourceDocumentId"), new CreateIndexOptions { Unique = false }));
        await Collection<AppUser>("users").Indexes.CreateOneAsync(new CreateIndexModel<AppUser>(
            Builders<AppUser>.IndexKeys.Ascending(x => x.Email), new CreateIndexOptions { Unique = true }));
        await Collection<Tenant>("tenants").Indexes.CreateOneAsync(new CreateIndexModel<Tenant>(
            Builders<Tenant>.IndexKeys.Ascending(x => x.Code), new CreateIndexOptions { Unique = true }));
    }
}
public sealed class TenantRepository<T>(MongoStore store,string collection) where T:TenantDocument
{
    readonly IMongoCollection<T> c=store.Collection<T>(collection);
    public Task<List<T>> List(string tenant,int limit=500)=>c.Find(x=>x.TenantId==tenant).Limit(limit).ToListAsync();
    public async Task<T?> Get(string tenant,string id)
    {
        var item = await c.Find(x=>x.TenantId==tenant&&x.Id==id).FirstOrDefaultAsync();
        return item is null ? null : item;
    }
    public Task Insert(T entity,string tenant){entity.TenantId=tenant;return c.InsertOneAsync(entity);}
    public Task Replace(T entity,string tenant){entity.TenantId=tenant;entity.UpdatedAtUtc=DateTime.UtcNow;return c.ReplaceOneAsync(x=>x.TenantId==tenant&&x.Id==entity.Id,entity); }
    public Task Delete(string tenant,string id)=>c.DeleteOneAsync(x=>x.TenantId==tenant&&x.Id==id);
}
public static class SeedData
{
    public static async Task Run(MongoStore s, Microsoft.AspNetCore.Identity.IPasswordHasher<AppUser> hasher,
        string? developmentAdminPassword)
    {
        var tenants = s.Collection<Tenant>("tenants");
        foreach (var (code, name) in new[] { ("JEC", "Jyoti Electric Centre"), ("ECO", "Eco Electric Co") })
            if (await tenants.Find(x => x.Code == code).FirstOrDefaultAsync() is null)
                await tenants.InsertOneAsync(new Tenant { Code = code, Name = name });

        var users = s.Collection<AppUser>("users");
        if (await users.Find(x => x.Email == "admin@mybill.local").FirstOrDefaultAsync() is null)
        {
            if (string.IsNullOrWhiteSpace(developmentAdminPassword))
                throw new InvalidOperationException("MyBill:DevelopmentAdminPassword must be set for first-run development seeding.");
            var u = new AppUser
            {
                Email = "admin@mybill.local",
                DisplayName = "Platform Administrator",
                Role = Roles.GlobalAdmin,
                IsActive = true
            };
            u.PasswordHash = hasher.HashPassword(u, developmentAdminPassword);
            await users.InsertOneAsync(u);
        }

        foreach (var tenant in await tenants.Find(_ => true).ToListAsync())
        {
            var accounts = s.Collection<Account>("accounts");
            if (await accounts.CountDocumentsAsync(x => x.TenantId == tenant.Id) == 0)
            {
                var rows = new[] {
                    ("1000","Cash","Assets"), ("1010","Bank","Assets"), ("1100","Accounts Receivable","Assets"),
                    ("1200","Inventory","Assets"), ("2000","Accounts Payable","Liabilities"),
                    ("2100","Output GST","Liabilities"), ("2110","Input GST","Assets"), ("3000","Owner Equity","Equity"),
                    ("4000","Sales","Income"), ("4100","Sales Returns","Income"), ("5000","Purchases","Expenses"),
                    ("5100","COGS","Expenses"), ("5200","Rent","Expenses"), ("5300","Salaries","Expenses"),
                    ("5400","Electricity","Expenses"), ("5500","Transport","Expenses"), ("6000","Tax Expense","Expenses")
                };
                await accounts.InsertManyAsync(rows.Select(x => new Account
                {
                    TenantId = tenant.Id,
                    Code = x.Item1,
                    Name = x.Item2,
                    Group = x.Item3,
                    IsSystem = true
                }));
            }
        }
    }
}
