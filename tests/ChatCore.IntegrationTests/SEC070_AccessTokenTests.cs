using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ChatCore.IntegrationTests;

/// <summary>SEC-070: only access tokens that this system signed for itself are accepted, and the key can be changed.</summary>
[Collection(nameof(AccountTests))]
public sealed class SEC070_AccessTokenTests(AccountSystem accounts)
{
    [Fact]
    public async Task Token_has_the_claims_and_the_algorithm_of_ADR_0013()
    {
        var session = await accounts.SignInNewAsync();

        var (header, payload) = Read(session.AccessToken);

        Assert.Equal("ES256", (string?)header["alg"]);
        Assert.Equal(accounts.System.SigningKey.Kid, (string?)header["kid"]);
        Assert.Equal($"{session.UserId}", (string?)payload["sub"]);
        Assert.Equal($"{session.SessionId}", (string?)payload["sid"]);
        Assert.Equal($"{session.DeviceId}", (string?)payload["did"]);
        Assert.Equal($"{Cluster.WorkspaceId}", (string?)payload["wid"]);
        Assert.Equal("""["pwd"]""", payload["amr"]!.ToJsonString());
        Assert.Equal(300, (long)payload["exp"]! - (long)payload["iat"]!);
    }

    public static TheoryData<string> Forgeries =>
    [
        "none", "HS256 with the public key", "other key", "unknown kid", "no kid", "other issuer", "other audience",
        "no audience", "expired", "no expiry", "not yet valid", "other type", "changed payload", "no session",
        "DER signature",
    ];

    [Theory]
    [MemberData(nameof(Forgeries))]
    public async Task Forged_or_foreign_token_is_refused(string kind)
    {
        var session = await accounts.SignInNewAsync();
        var (header, payload) = Read(session.AccessToken);
        var key = accounts.System.SigningKey;
        var now = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds();
        var started = With(payload, "nbf", now - 331);
        // The construction itself is right, so that each case is refused for its own reason.
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(Sign(header, payload, key.Key)));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(Sign(header, started, key.Key)));

        var token = kind switch
        {
            "none" => $"{Encode(With(header, "alg", "none"))}.{Encode(payload)}.",
            "HS256 with the public key" => SignHmac(With(header, "alg", "HS256"), payload, key.Key.ExportSubjectPublicKeyInfo()),
            "other key" => Sign(header, payload, new TestKey("other").Key),
            "unknown kid" => Sign(With(header, "kid", "other"), payload, key.Key),
            "no kid" => Sign(With(header, "kid", null), payload, key.Key),
            "other issuer" => Sign(header, With(payload, "iss", "somebody"), key.Key),
            "other audience" => Sign(header, With(payload, "aud", "somebody"), key.Key),
            "no audience" => Sign(header, With(payload, "aud", null), key.Key),
            "expired" => Sign(header, With(started, "exp", now - 31), key.Key), // 30 s of tolerance.
            "no expiry" => Sign(header, With(payload, "exp", null), key.Key),
            "not yet valid" => Sign(header, With(payload, "nbf", now + 60), key.Key),
            "other type" => Sign(With(header, "typ", "JWT"), payload, key.Key),
            "changed payload" => string.Join('.',
                Encode(header), Encode(With(payload, "sub", $"{Cluster.NewId()}")), session.AccessToken.Split('.')[2]),
            "no session" => Sign(header, With(payload, "sid", null), key.Key),
            _ => Sign(header, payload, key.Key, DSASignatureFormat.Rfc3279DerSequence),
        };

        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(token));
    }

    [Fact]
    public async Task Token_within_the_tolerance_of_30_seconds_still_works()
    {
        var session = await accounts.SignInNewAsync();
        var (header, payload) = Read(session.AccessToken);
        var now = TimeProvider.System.GetUtcNow().ToUnixTimeSeconds();
        var justExpired = With(With(payload, "nbf", now - 310), "exp", now - 10);

        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(Sign(header, justExpired, accounts.System.SigningKey.Key)));
    }

    [Fact]
    public async Task Signing_key_changes_without_signing_anybody_out()
    {
        // The steps of RB-11. An api reads its keys when it starts.
        var (old, next) = (accounts.System.SigningKey, new TestKey("test-2"));
        var session = await accounts.SignInNewAsync();
        try
        {
            await accounts.System.WriteSecretAsync("jwt_signing_keys", TestKey.SetOf(old, next));
            var prepared = accounts.Start("api");
            await accounts.System.WriteSecretAsync("jwt_signing_keys", TestKey.SetOf(next, old));
            var changed = accounts.Start("api");

            var refreshed = await TestSession.ReadAsync(
                await accounts.PostSessionAsync("refresh", session.Cookie, api: changed), sent: session.Cookie);

            Assert.Equal("test-2", (string?)Read(refreshed.AccessToken).Header["kid"]);
            // Both processes run side by side during the deployment, and both tokens work with both.
            foreach (var api in new[] { prepared, changed })
            {
                Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(session.AccessToken, api));
                Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(refreshed.AccessToken, api));
            }

            await accounts.System.WriteSecretAsync("jwt_signing_keys", TestKey.SetOf(next));
            var cleaned = accounts.Start("api");
            Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(session.AccessToken, cleaned));
            Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(refreshed.AccessToken, cleaned));
        }
        finally
        {
            await accounts.System.WriteSecretAsync("jwt_signing_keys", TestKey.SetOf(old));
        }
    }

    [Fact]
    public async Task Published_key_set_has_only_public_parts_and_verifies_a_token()
    {
        var session = await accounts.SignInNewAsync();

        var set = await accounts.Api.Client.GetFromJsonAsync<JsonObject>(
            "/.well-known/jwks.json", TestContext.Current.CancellationToken);

        var key = Assert.Single(set!["keys"]!.AsArray())!.AsObject();
        Assert.Equal(["alg", "crv", "kid", "kty", "use", "x", "y"], key.Select(field => field.Key).Order());
        using var verifier = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = Decode(key["x"]), Y = Decode(key["y"]) },
        });
        var parts = session.AccessToken.Split('.');
        Assert.True(verifier.VerifyData(
            Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256));

        static byte[] Decode(JsonNode? value) => Base64Url.DecodeFromChars((string?)value);
    }

    [Fact]
    public async Task Development_token_is_worth_nothing_where_it_is_switched_off_and_JWT_works_in_both()
    {
        var strict = accounts.Start("api", ("Auth:DevTokens", "false"));
        var session = await accounts.SignInNewAsync();
        var developer = new User(session.UserId, session.DeviceId).Token;

        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(developer));
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync(developer, strict));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(session.AccessToken));
        Assert.Equal(HttpStatusCode.OK, await accounts.UseAsync(session.AccessToken, strict));
        // Something that looks like both is neither.
        Assert.Equal(HttpStatusCode.Unauthorized, await accounts.UseAsync($"{developer}.{session.AccessToken}"));
    }

    [Fact]
    public async Task User_acts_as_themselves_in_other_modules()
    {
        var (alice, mallory) = (await accounts.SignInNewAsync(), await accounts.SignInNewAsync());
        var conversation = await accounts.System.CreateConversationAsync(alice.UserId);

        Assert.Equal(HttpStatusCode.OK, await ReadAsync(alice));
        Assert.Equal(HttpStatusCode.NotFound, await ReadAsync(mallory));

        async Task<HttpStatusCode> ReadAsync(TestSession reader)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/conversations/{conversation}/messages?after_seq=0");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", reader.AccessToken);
            using var response = await accounts.Api.Client.SendAsync(request, TestContext.Current.CancellationToken);
            return response.StatusCode;
        }
    }

    private static (JsonObject Header, JsonObject Payload) Read(string token)
    {
        var parts = token.Split('.');
        return (Parse(parts[0]), Parse(parts[1]));

        static JsonObject Parse(string part) => JsonNode.Parse(Base64Url.DecodeFromChars(part))!.AsObject();
    }

    private static JsonObject With(JsonObject source, string field, JsonNode? value)
    {
        var copy = source.DeepClone().AsObject();
        copy.Remove(field);
        if (value is not null)
        {
            copy[field] = value;
        }

        return copy;
    }

    private static string Encode(JsonObject part) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(part));

    private static string Sign(
        JsonObject header,
        JsonObject payload,
        ECDsa key,
        DSASignatureFormat format = DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
    {
        var text = $"{Encode(header)}.{Encode(payload)}";
        return $"{text}.{Base64Url.EncodeToString(key.SignData(Encoding.ASCII.GetBytes(text), HashAlgorithmName.SHA256, format))}";
    }

    private static string SignHmac(JsonObject header, JsonObject payload, byte[] key)
    {
        var text = $"{Encode(header)}.{Encode(payload)}";
        return $"{text}.{Base64Url.EncodeToString(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(text)))}";
    }
}
