using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using MyBill.Domain;
using MyBill.Infrastructure;

internal static class DevelopmentAdminReset
{
    private const string AdminEmail = "admin@mybill.local";

    public static async Task RunAsync(IHostEnvironment environment, IConfiguration configuration)
    {
        if (!environment.IsDevelopment())
            throw new InvalidOperationException("The admin reset command is available only in the Development environment.");
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new InvalidOperationException("The admin reset command requires an interactive terminal.");

        var settings = configuration.GetSection("MongoDbSettings").Get<MongoDbSettings>()
            ?? throw new InvalidOperationException("MongoDB settings are missing.");
        if (string.IsNullOrWhiteSpace(settings.ConnectionString) || string.IsNullOrWhiteSpace(settings.DatabaseName))
            throw new InvalidOperationException("Configure the MongoDB connection string and database name first.");

        Console.WriteLine($"This changes {AdminEmail} in database '{settings.DatabaseName}'.");
        Console.WriteLine("Only use this command with a development database, never a shared or production database.");
        Console.Write("Type the database name to confirm: ");
        if (!string.Equals(Console.ReadLine(), settings.DatabaseName, StringComparison.Ordinal))
            throw new InvalidOperationException("Database confirmation did not match; no changes were made.");

        var password = ReadPassword("New password (at least 12 characters): ");
        var confirmation = ReadPassword("Confirm password: ");
        if (password.Length < 12 || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Password must contain at least 12 characters.");
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
            throw new InvalidOperationException("Passwords did not match; no changes were made.");

        var store = new MongoStore(Options.Create(settings));
        var users = store.Collection<AppUser>("users");
        var user = await users.Find(x => x.Email == AdminEmail && x.Role == Roles.GlobalAdmin && x.IsActive).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("An active seeded GlobalAdmin account was not found. Start the API to seed it first.");
        var hash = new PasswordHasher<AppUser>().HashPassword(user, password);
        var result = await users.UpdateOneAsync(
            x => x.Id == user.Id && x.Email == AdminEmail && x.Role == Roles.GlobalAdmin && x.IsActive,
            Builders<AppUser>.Update.Set(x => x.PasswordHash, hash).Set(x => x.SecurityStamp, Guid.NewGuid().ToString("N")));
        if (result.MatchedCount != 1)
            throw new InvalidOperationException("The account changed during the reset; no password was updated.");
        Console.WriteLine("Password updated. Sign in with admin@mybill.local and the new password.");
    }

    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        var password = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (password.Length > 0) password.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
                password.Append(key.KeyChar);
        }
        Console.WriteLine();
        return password.ToString();
    }
}
