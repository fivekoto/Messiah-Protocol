namespace Messiah.Core;

internal enum Touch { Personal, Secret, Changed, Deleted }

/// <summary>What one program did in five minutes: internet traffic and how many of your files. No names of files, no addresses.</summary>
internal readonly record struct Times(string Program, string Image, long Sent, long Received, long Personal, long Secrets, long Changed, long Deleted)
{
    public bool Any => Sent + Received + Personal + Secrets + Changed + Deleted > 0;
}
