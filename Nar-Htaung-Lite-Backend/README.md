# Local authentication API

This .NET 10 API owns user accounts in MySQL. Registration creates an account and login
returns a signed access token. Clients can request a persistent session to renew access
tokens until they sign out. Sign-out revokes the session token. Previously issued access
tokens expire after their normal 15-minute lifetime.

The solution separates HTTP endpoints (Backend), authentication logic (Domain), MySQL
access (Database), and request and response types (Models).

Create a MySQL database such as `nar_htaung_lite_auth` and apply the [auth schema](../Nar-Htaung-Lite.Database/Authentication/schema.sql)
to it using a database administrator. Use a separate login for the API with SELECT and INSERT
on that database's `users` table and SELECT, INSERT, and DELETE on `auth_sessions`.
For an existing installation, reapply the schema to add `auth_sessions` before deploying
the updated API.

From this backend directory in PowerShell 7, create a local key and configure development
user secrets. Substitute the MySQL connection details for your own database.

```powershell
$keyDirectory = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NarHtaungLite'
New-Item -ItemType Directory -Path $keyDirectory -Force | Out-Null
$keyPath = Join-Path $keyDirectory 'auth-local.pem'
if (-not (Test-Path -LiteralPath $keyPath)) {
    $rsa = [System.Security.Cryptography.RSA]::Create(2048)
    try {
        [IO.File]::WriteAllText($keyPath, $rsa.ExportPkcs8PrivateKeyPem())
        [IO.File]::WriteAllText((Join-Path $keyDirectory 'auth-local-public.pem'), $rsa.ExportSubjectPublicKeyInfoPem())
    } finally {
        $rsa.Dispose()
    }
}
dotnet user-secrets set 'Auth:SigningKeyPath' $keyPath
dotnet user-secrets set 'ConnectionStrings:Auth' 'Server=127.0.0.1;Port=3306;Database=nar_htaung_lite_auth;User ID=nhl_auth;Password=YOUR_LOCAL_PASSWORD'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --no-launch-profile --urls http://127.0.0.1:5085
```

The same settings can be supplied through `Auth__SigningKeyPath` and
`ConnectionStrings__Auth` environment variables. Keep the private PEM outside source control.
The example listens on loopback for local testing.

| Request | JSON body | Success |
| --- | --- | --- |
| `POST /api/auth/register` | `{ "email": "listener@example.com", "displayName": "Listener", "password": "sample-local-password" }` | `201` with `id`, `email`, and `displayName` |
| `POST /api/auth/login` | `{ "email": "listener@example.com", "password": "sample-local-password" }` | `200` with `accessToken`, `tokenType`, `expiresIn` (seconds), and `user` |

Send `"rememberSession": true` with login to receive a `refreshToken`. Send that token
as `{ "refreshToken": "..." }` to `POST /api/auth/refresh` to obtain an access
token, or to `POST /api/auth/logout` to revoke the session. The app requires the
account server to be reachable when signing out.

Invalid registration returns `400`, duplicate emails return `409`, and invalid
credentials return `401`. The two endpoints share a local IP rate limit.
The access token is valid for 15 minutes. It uses RS256, issuer `nar-htaung-lite-auth`,
audience `nar-htaung-lite-api`, the stable MySQL user ID as its `sub` claim, and the
display name as its `name` claim. The [sharing Worker](../sharing-worker/README.md)
verifies tokens using the public PEM.
