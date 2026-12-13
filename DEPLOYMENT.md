# MyBill Deployment Guide

## Required secrets

Configure these outside source control:

- `MongoDbSettings__ConnectionString`
- `MongoDbSettings__DatabaseName`
- `JwtSettings__Key` - at least 64 bytes
- `JwtSettings__Issuer`
- `JwtSettings__Audience`
- `MyBill__DevelopmentAdminPassword` - development only

The API does not start when the MongoDB connection or JWT signing key is missing.

## Ubuntu build

```bash
dotnet restore MyBill.slnx
dotnet publish src/MyBill.Api/MyBill.Api.csproj -c Release -o /srv/mybill/api
dotnet publish src/MyBill.Blazor/MyBill.Blazor.csproj -c Release -o /srv/mybill/blazor
```

## systemd

Run the API and Blazor as separate services. Set `ASPNETCORE_ENVIRONMENT=Production`, bind both applications to loopback addresses, and set secrets in each service's `EnvironmentFile`.

```ini
[Unit]
Description=MyBill API
After=network.target

[Service]
WorkingDirectory=/srv/mybill/api
ExecStart=/usr/bin/dotnet /srv/mybill/api/MyBill.Api.dll
Environment=ASPNETCORE_URLS=http://127.0.0.1:7101
EnvironmentFile=/etc/mybill/api.env
Restart=always
User=www-data

[Install]
WantedBy=multi-user.target
```

## Nginx

Terminate HTTPS at Nginx and proxy `/` to Blazor and `/api/` to the API on separate hostnames or locations. Restrict CORS in production to approved frontend origins.

```nginx
server {
    listen 443 ssl;
    server_name api.mybill.example;

    location / {
        proxy_pass http://127.0.0.1:7101;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    }
}
```

Enable TLS certificates, firewall rules, MongoDB Atlas network restrictions, TLS for MongoDB, structured logging and `/api/health` monitoring.

## MongoDB backup

Use MongoDB Atlas continuous backups or `mongodump` against a production Atlas connection. Test restores regularly. Never run destructive migration commands against a live database.

## Rollback

Publish immutable release directories, keep the previous release, and switch the systemd WorkingDirectory and ExecStart paths after stopping the service. Restore application configuration before restarting.
