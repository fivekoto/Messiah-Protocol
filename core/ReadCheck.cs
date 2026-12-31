using System.IO.MemoryMappedFiles;

namespace Messiah.Core;

internal sealed partial class EtwMonitor
{
    // --- Opened, or read? ----------------------------------------------------------------------------

    private readonly OpenedOnly contents = new();
    private Proc? probe;
    private volatile bool tells;
    private int lostThen;
    private const string ProbeName = "messiah-read-check-";

    /// <summary>
    /// Can this computer tell an opened file from a read one? True only after Messiah has tried it on files of its
    /// own, and only while no events were lost. Otherwise every opened file counts as read, as before 2.0.13.
    /// </summary>
    internal bool Tells
    {
        get
        {
            if (!tells)
                return false;
            if (Environment.TickCount64 - lostAskedAt > 5000)
            {
                lostAskedAt = Environment.TickCount64;
                if (Lost > lostThen)
                    tells = false; // the reading may be among what was lost
            }
            return tells;
        }
        set { tells = value; lostThen = int.MaxValue; } // the tests have no events of Windows
    }

    private long lostAskedAt;

    internal bool? OpenedWorks, ReadWorks, MappedWorks;

    /// <summary>One file only opened, one read, one read through memory. What the events say about them decides.</summary>
    internal void CheckReading(int wait = 5000)
    {
        tells = false;
        var names = new[] { "opened", "read", "mapped" }.Select(n => Path.Combine(Paths.DataDir, ProbeName + n + ".tmp")).ToArray();
        try
        {
            Thread.Sleep(wait); // the stream has just been started
            foreach (var name in names)
                File.WriteAllBytes(name, new byte[4096]);
            var me = new Proc { Pid = ownPid, Image = Environment.ProcessPath ?? "", Start = DateTime.Now };
            lock (gate)
                probe = me;
            using (File.OpenHandle(names[0])) { }
            File.ReadAllBytes(names[1]);
            using (var map = MemoryMappedFile.CreateFromFile(names[2], FileMode.Open, null, 0, MemoryMappedFileAccess.Read))
            using (var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read))
                view.ReadByte(100);
            Thread.Sleep(wait); // events come about a second late
            lock (gate)
            {
                probe = null;
                OpenedWorks = me.Contents.TryGetValue(names[0], out var a) && !a;
                ReadWorks = me.Contents.TryGetValue(names[1], out var b) && b;
                MappedWorks = me.Contents.TryGetValue(names[2], out var c) && c;
            }
            lostThen = Lost;
            tells = OpenedWorks == true && ReadWorks == true && MappedWorks == true;
            bus.Info(tells
                ? T("Отворен и прочетен файл се различават на този компютър.")
                : T($"Отворен и прочетен файл не се различават на този компютър (отворен: {OpenedWorks}, прочетен: {ReadWorks}, през паметта: {MappedWorks}). Всеки отворен файл се брои за прочетен."));
        }
        catch (Exception e) { bus.Info(T($"Проверката отворен или прочетен файл не стана: {e.Message}")); }
        finally
        {
            lock (gate)
                probe = null;
            foreach (var name in names)
                try { File.Delete(name); } catch { }
        }
    }

    /// <summary>What was opened was counted for a leak: from here on follow what is done with it.</summary>
    internal void OpenedAs(ulong handle, int pid, string path)
    {
        lock (gate)
            OpenedAs(handle, Get(pid), path);
    }

    private void OpenedAs(ulong handle, Proc p, string path)
    {
        if (p == probe || p.Fresh.ContainsKey(path))
            contents.Opened(handle, p, path);
    }

    internal void OnRead(ulong handle)
    {
        Work.Read(handle);
        if (Visits.Any && Visits.Read(handle) is { } v)
            Visited(v.P, v.Path, v.Folder);
        if (contents.Follows(handle))
            lock (gate)
                contents.Read(handle);
    }

    internal void OnMapped(int pid, ulong file)
    {
        Work.Mapped(pid, file);
        if (Visits.Any)
            Visits.Mapped(pid, file);
        if (contents.Any)
            lock (gate)
                contents.Mapped(pid, file);
    }

    internal void OnClosed(ulong handle, ulong file)
    {
        Work.Closed(handle, file);
        if (Visits.Any && Visits.Closed(handle, file) is { } v)
            Visited(v.P, v.Path, v.Folder);
        if (contents.Follows(handle))
            lock (gate)
                contents.Closed(handle, file);
    }

    /// <summary>Every program of the tree that opened it is known to have closed it without reading.</summary>
    private bool OnlyOpened(List<Proc> tree, string path) =>
        tree.Where(t => t.Fresh.ContainsKey(path)).All(t => t.Contents.TryGetValue(path, out var read) && !read);
}
