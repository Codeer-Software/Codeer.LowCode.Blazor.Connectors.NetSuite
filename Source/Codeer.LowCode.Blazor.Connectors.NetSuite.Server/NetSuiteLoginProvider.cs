using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Codeer.LowCode.Blazor.Extras.Server.Auth;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Server
{
    /// <summary>NetSuite のアカウントでのログインの設定。appsettings のセクション名はアプリが決める (Example は "NetSuiteLogin")。</summary>
    public class NetSuiteLoginSettings
    {
        /// <summary>ログイン画面のボタンに出す名前。空なら "NetSuite"。</summary>
        public string DisplayName { get; set; } = string.Empty;

        /// <summary>インテグレーションレコード (Authorization Code Grant) の Client ID。</summary>
        public string ClientId { get; set; } = string.Empty;

        /// <summary>インテグレーションレコードの Client Secret。appsettings.Development.json / 環境変数に置く (リポジトリには置かない)。</summary>
        public string ClientSecret { get; set; } = string.Empty;

        /// <summary>アカウント固有の SuiteTalk の URL (データソースの ServiceUrl と同じ。https://&lt;アカウント ID&gt;.suitetalk.api.netsuite.com)。</summary>
        public string ServiceUrl { get; set; } = string.Empty;

        /// <summary>
        /// NetSuite のアカウントでログインした人は、その人の NetSuite のロールの権限で読み書きする (<see cref="NetSuiteUserAccess"/>)。既定は false (データソースの接続 = 連携用のロールで読み書きする)。
        /// true にすると、ログインのときに REST Web Services の利用 (scope rest_webservices) も求める。インテグレーションレコードの Scope に REST Web Services を足し、
        /// ログインする人のロールに REST Web Services と Log in using OAuth 2.0 Access Tokens の権限を付けておく。
        /// </summary>
        public bool UseUserAccess { get; set; }

        public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
    }

    /// <summary>
    /// NetSuite のアカウントでのログイン (OpenID Connect)。
    /// 本人は ID トークンの sub (「ロールの ID;従業員の internal ID」) の従業員の internal ID で決める。ユーザー名 (アプリのユーザーと突き合わせる値) は従業員の internal ID。
    /// メールは突き合わせに使わない (NetSuite は email_verified を false で返す = 確かめられたメールとして扱えない)。
    /// </summary>
    public class NetSuiteLoginProvider : OidcLoginProvider
    {
        public const string DefaultName = "NetSuite";

        public NetSuiteLoginProvider(NetSuiteLoginSettings settings, string name = DefaultName)
            : base(name, string.IsNullOrWhiteSpace(settings.DisplayName) ? DefaultName : settings.DisplayName,
                  settings.ClientId, settings.ClientSecret, settings.ServiceUrl.TrimEnd('/'),
                  settings.UseUserAccess ? ["openid", "email", NetSuiteUserAccess.RestScope] : ["openid", "email"], string.Empty, []) { }

        public override ExternalLoginIdentity? CreateIdentity(ClaimsPrincipal principal, out string error)
        {
            error = string.Empty;
            var subject = principal.FindFirst("sub")?.Value;
            var employeeId = GetEmployeeId(subject);
            if (subject == null || employeeId == null)
            {
                error = ExternalLoginError.InvalidClaims;
                return null;
            }
            return new ExternalLoginIdentity
            {
                Provider = Name,
                Subject = subject,
                LoginName = employeeId,
                Email = principal.FindFirst("email")?.Value,
                Issuer = principal.FindFirst("iss")?.Value,
                Claims = principal,
            };
        }

        /// <summary>
        /// ログアウトはアプリの Cookie を消すだけ (NetSuite のセッションは残る)。
        /// NetSuite の end_session はアプリの戻り先 (post_logout_redirect_uri) に戻さず NetSuite のログアウトのページで終わるため、アプリのログイン画面に戻れない。
        /// </summary>
        public override Task<bool> HasIdpSignOutAsync(OpenIdConnectOptions options) => Task.FromResult(false);

        /// <summary>sub (「ロールの ID;従業員の internal ID」) の従業員の internal ID。形が違えば null。</summary>
        internal static string? GetEmployeeId(string? subject)
        {
            var parts = subject?.Split(';');
            if (parts == null || parts.Length != 2) return null;
            return parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)) ? parts[1] : null;
        }
    }
}
