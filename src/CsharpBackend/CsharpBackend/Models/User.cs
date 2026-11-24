using System.Text.Json.Serialization;

namespace CsharpBackend.Models
{
    public class User
    {

        public int Id { get; set; }
        public string Login { get; set; } = "";

        // The existing client sends a lowercase MD5 digest, not plaintext.
        [JsonIgnore]
        public string Password { get; set; } = "";

        public bool IsAdmin => Login == "admin";
    }
}
