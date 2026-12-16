using HomeManager.WindowsApp.Services;

namespace HomeManager.WindowsApp.Models;

internal record Label(string Name = "", string Room = "", bool Starred = false);
internal record Saved(string Id, string Name, string Address, string? Kind = null);

internal class Settings
{
    public bool? ListView { get; set; }
    public List<Saved> Saved { get; set; } = [];
    public Dictionary<string, Label> Labels { get; set; } = [];

    public Label Find(Device d) => d.Keys.Select(key => Labels.GetValueOrDefault(key)).FirstOrDefault(x => x != null) ?? new();

    public void Set(Device d, Label label)
    {
        foreach (var key in d.Keys)
            Labels[key] = label;
    }

    public IEnumerable<Device> SavedDevices()
    {
        foreach (var saved in Saved)
        {
            Uri url;
            try { url = AddressPolicy.Check(saved.Address, false); }
            catch (ArgumentException) { continue; }
            yield return new(saved.Id, saved.Name, "Saved address", url.Host, url, Kind: saved.Kind);
        }
    }
}

internal record Device(string Id, string Name, string Source, string Host, Uri? Page = null, Entity? Entity = null,
    bool Group = false, string[]? Aliases = null, string? Kind = null)
{
    public IEnumerable<string> Keys => (Aliases ?? []).Prepend(Id);
    public bool IsCast => Id.StartsWith("cast:", StringComparison.Ordinal);
    public string? SavedId => Keys.FirstOrDefault(key => key.StartsWith("saved:", StringComparison.Ordinal));

    // Coalesce a single advertised receiver and a single management page at one address.
    // Two receivers, distinct saved URLs, groups and hub entities must remain independent.
    public static IEnumerable<Device> Merge(IEnumerable<Device> input)
    {
        foreach (var group in input.GroupBy(d => d.Host, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var separate in group.Where(d => d.Group || d.Entity != null)) yield return separate;
            var items = group.Where(d => !d.Group && d.Entity == null).OrderByDescending(d => d.IsCast)
                .ThenByDescending(d => d.SavedId != null).ThenByDescending(d => d.Id.StartsWith("ssdp:")).ToArray();
            if (items.Length == 0) continue;
            if (group.Key.Length == 0 || items.GroupBy(d => d.Source).Any(g => g.Count() > 1))
            {
                foreach (var item in items) yield return item;
                continue;
            }
            yield return items[0] with
            {
                Source = string.Join(" · ", items.Select(d => d.Source)),
                Page = items.Select(d => d.Page).FirstOrDefault(url => url != null),
                Aliases = items.Skip(1).Select(d => d.Id).ToArray()
            };
        }
    }
}
