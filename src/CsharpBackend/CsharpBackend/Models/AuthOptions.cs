using System.Security.Cryptography;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;

namespace CsharpBackend.Models
{
    public sealed class AuthOptions
    {
        internal const string Issuer = "I";
        internal const string Audience = "APIclients";
        private const int KeyLength = 32;

        private AuthOptions(byte[] key) => SigningKey = new SymmetricSecurityKey(key);

        internal SecurityKey SigningKey { get; }

        internal static AuthOptions Load(string dataDirectory)
        {
            var path = Path.Combine(dataDirectory, "jwt.key");
            if (File.Exists(path))
            {
                var existing = File.ReadAllBytes(path);
                if (existing.Length != KeyLength)
                    throw new InvalidDataException($"JWT key must be {KeyLength} bytes: {path}");
                return new AuthOptions(existing);
            }

            var key = RandomNumberGenerator.GetBytes(KeyLength);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, key);
                File.Move(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
            return new AuthOptions(key);
        }

        internal object GenerateToken(bool isAdmin)
        {
            var now = DateTime.UtcNow;
            Claim[] claims =
            [
                new(ClaimsIdentity.DefaultNameClaimType, "user"),
                new(ClaimsIdentity.DefaultRoleClaimType, isAdmin ? "admin" : "guest")
            ];
            var jwt = new JwtSecurityToken(
                issuer: Issuer,
                audience: Audience,
                notBefore: now,
                expires: now.AddHours(24),
                claims: claims,
                signingCredentials: new SigningCredentials(SigningKey, SecurityAlgorithms.HmacSha256));
            var encodedJwt = new JwtSecurityTokenHandler().WriteToken(jwt);
            return new { token = encodedJwt };
        }
    }
}
