using System.Security.Claims;
using Codeer.LowCode.Blazor.Connectors.NetSuite.Server;
using Codeer.LowCode.Blazor.Extras.Server.Auth;

namespace Codeer.LowCode.Blazor.Connectors.NetSuite.Test
{
    /// <summary>NetSuite のログインの本人の決め方: sub (「ロールの ID;従業員の internal ID」) の従業員の internal ID。メールは使わない。</summary>
    public class NetSuiteLoginProviderTest
    {
        static NetSuiteLoginProvider Create()
            => new(new NetSuiteLoginSettings { ClientId = "client", ClientSecret = "secret", ServiceUrl = "https://example.suitetalk.api.netsuite.com/" });

        static ClaimsPrincipal Principal(params (string Type, string Value)[] claims)
            => new(new ClaimsIdentity(claims.Select(e => new Claim(e.Type, e.Value)), "test"));

        [Test]
        public void 従業員のinternal_IDがユーザー名になる_email_verifiedがfalseでも通る()
        {
            var identity = Create().CreateIdentity(Principal(("sub", "3;1234"), ("email", "someone@example.com"), ("email_verified", "false")), out var error);
            Assert.That(error, Is.Empty);
            Assert.That((identity?.Provider, identity?.Subject, identity?.LoginName, identity?.Email), Is.EqualTo(("NetSuite", "3;1234", "1234", "someone@example.com")));
        }

        [Test]
        public void 同じ従業員はロールが違っても同じユーザー名()
        {
            var a = Create().CreateIdentity(Principal(("sub", "3;1234")), out _);
            var b = Create().CreateIdentity(Principal(("sub", "1018;1234")), out _);
            Assert.That(a?.LoginName, Is.EqualTo(b?.LoginName));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("1234")]
        [TestCase("3;")]
        [TestCase(";1234")]
        [TestCase("3;1234;5")]
        [TestCase("3;12a4")]
        [TestCase("someone@example.com")]
        public void subの形が違えば断る(string? sub)
        {
            var principal = sub == null ? Principal(("email", "someone@example.com")) : Principal(("sub", sub), ("email", "someone@example.com"));
            Assert.That(Create().CreateIdentity(principal, out var error), Is.Null);
            Assert.That(error, Is.EqualTo(ExternalLoginError.InvalidClaims));
        }

        [Test]
        public async Task ログアウトはNetSuiteのセッションを終わらせない()
            => Assert.That(await Create().HasIdpSignOutAsync(new Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectOptions()), Is.False);

        [Test]
        public void 名前と表示名の既定()
        {
            var provider = Create();
            Assert.That((provider.Name, provider.DisplayName), Is.EqualTo(("NetSuite", "NetSuite")));
        }
    }
}
