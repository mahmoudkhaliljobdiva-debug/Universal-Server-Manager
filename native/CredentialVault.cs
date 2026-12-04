using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace UniversalServerManager;

public sealed record ServerSecrets(string SshPassword="",string KeyPassphrase="",string ElevationPassword="");
public static class CredentialVault
{
    static readonly string Folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"UniversalServerManager","credentials");
    static string FileFor(string id)
    {
        if(!Regex.IsMatch(id,@"\A[a-zA-Z0-9_-]{1,80}\z"))throw new ArgumentException("Invalid credential identifier.");
        return Path.Combine(Folder,id+".dpapi");
    }
    static string Read(string id)
    {
        var file=FileFor(id);if(!File.Exists(file))return "";
        byte[] data=ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
        try{return Encoding.UTF8.GetString(data);}finally{CryptographicOperations.ZeroMemory(data);}
    }
    static void Write(string id,string value)
    {
        var file=FileFor(id);
        if(string.IsNullOrEmpty(value)){File.Delete(file);return;}
        Directory.CreateDirectory(Folder);
        byte[] plain=Encoding.UTF8.GetBytes(value);
        try
        {
            byte[] cipher=ProtectedData.Protect(plain,null,DataProtectionScope.CurrentUser);
            string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{File.WriteAllBytes(temp,cipher);File.Move(temp,file,true);}finally{File.Delete(temp);}
        }
        finally{CryptographicOperations.ZeroMemory(plain);}
    }
    public static ServerSecrets Get(Server s)
    {
        string json=Read("server-"+s.Id);
        return string.IsNullOrEmpty(json)?new():JsonSerializer.Deserialize<ServerSecrets>(json)??throw new InvalidDataException("Invalid saved credentials.");
    }
    public static void Save(Server s,ServerSecrets secrets)
    {
        if(new[]{secrets.SshPassword,secrets.KeyPassphrase,secrets.ElevationPassword}.Any(x=>x.Contains('\r')||x.Contains('\n')||x.Contains('\0')))throw new ArgumentException("Credentials cannot contain line breaks or NUL characters.");
        Write("server-"+s.Id,secrets==new ServerSecrets()?"":JsonSerializer.Serialize(secrets));
    }
    public static void Delete(Server s)=>Write("server-"+s.Id,"");
    public static string UpdateToken()=>Read("update-token");
    public static void SaveUpdateToken(string token)
    {
        if(token.Length>512||token.Any(char.IsWhiteSpace))throw new ArgumentException("Invalid access token format.");
        Write("update-token",token);
    }
    public static string Redact(string text,ServerSecrets s)
    {
        foreach(string secret in new[]{s.SshPassword,s.KeyPassphrase,s.ElevationPassword}.Where(x=>!string.IsNullOrEmpty(x)).Distinct().OrderByDescending(x=>x.Length))
            text=text.Replace(secret,"[REDACTED]",StringComparison.Ordinal);
        return text;
    }
}
