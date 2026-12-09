using System.Text.Json;

namespace MultiKeyDashboard.Modules.Remote;

/// <summary>Phone remote, part 2: the Stream Deck style button deck (pages, folders, buttons).</summary>
public sealed partial class RemoteModule
{
    private static readonly HashSet<string> LegacyEmojiIcons = new() { "⚡", "🚀", "🎮", "🎧", "🎙", "🎙️", "📸", "🎥", "🌐", "💬", "🧩", "🔗", "🛠", "🛠️", "💡", "📁", "🎵", "⭐" };

    private bool HandleDeck(string type, JsonElement payload)
    {
        switch (type)
        {
            case "getDeck":
                SendDeck();
                return true;
            case "saveDeck":
                SaveDeck(payload);
                return true;
            case "setDeckShowAll":
                _settings.DeckShowAll = ModuleContext.GetBool(payload, "on");
                _ctx.SaveSettings(_settings);
                SendState();
                BroadcastDeck();
                return true;
            case "pickIcon":
                PickDeckIcon(ModuleContext.GetString(payload, "buttonId"));
                return true;
            default:
                return false;
        }
    }

    /// <summary>The deck as stored, for the editor in the dashboard.</summary>
    private void SendDeck()
    {
        if (_disposed) return;
        _ctx.Post("remote.deck", new
        {
            deck = _settings.Deck,
            sizes = RemoteDeckRules.Sizes.Select(s => new { cols = s.Cols, rows = s.Rows }).ToList(),
            customIcons = _settings.Deck.Pages.SelectMany(p => p.Buttons)
                .Where(b => b.Icon.StartsWith("img:", StringComparison.Ordinal))
                .Select(b => b.Icon).Distinct()
                .ToDictionary(i => i, i => _ctx.Icons.GetCustomIconUrl(i) ?? "")
        });
    }

    private void SaveDeck(JsonElement payload)
    {
        DeckConfig? input;
        try
        {
            input = payload.TryGetProperty("deck", out var d) ? ModuleContext.Read<DeckConfig>(d) : null;
        }
        catch (JsonException)
        {
            input = null;
        }
        var deck = RemoteDeckRules.Normalize(input, _ => true, icon => _ctx.Icons.GetCustomIconUrl(icon) != null, out string? error);
        if (deck == null)
        {
            _ctx.Toast("Deck not saved: " + error, "error");
            SendDeck(); // Put the editor back to the saved deck.
            return;
        }

        var used = deck.Pages.SelectMany(p => p.Buttons).Select(b => b.Icon)
            .Where(i => i != "auto" && !i.StartsWith("img:", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        // Keep drawings we already have for icons that are still used; add new ones from the page.
        var icons = _settings.DeckIcons.Where(kv => used.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
        if (payload.TryGetProperty("icons", out var iconPayload))
        {
            foreach (var kv in RemoteDeckRules.CleanIcons(iconPayload, used)) icons[kv.Key] = kv.Value;
        }

        _settings.Deck = deck;
        _settings.DeckIcons = icons;
        _ctx.SaveSettings(_settings);
        BroadcastDeck();
    }

    private void PickDeckIcon(string buttonId)
    {
        if (buttonId.Length is 0 or > 40) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a picture for this button",
            Filter = "Pictures (*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;*.ico;*.svg)|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp;*.ico;*.svg",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(_ctx.MainWindow) != true) return;
        string? icon = _ctx.Icons.ImportCustomIcon(dialog.FileName, out string? error);
        if (icon == null)
        {
            _ctx.Toast("Could not use that picture: " + error, "error");
            return;
        }
        _ctx.Post("remote.iconPicked", new { buttonId, icon, url = _ctx.Icons.GetCustomIconUrl(icon) });
    }

    private void BroadcastDeck()
    {
        var server = _server;
        if (server == null || server.EventClientCount == 0) return;
        _ctx.OnUi(() => server.Broadcast("deck", BuildDeck()));
    }

    /// <summary>The deck for the phone (UI thread): resolved labels, icons and picture URLs.</summary>
    private object BuildDeck()
    {
        var deck = _settings.Deck;
        var bindings = _ctx.Config.Bindings.GroupBy(b => b.Id).ToDictionary(g => g.Key, g => g.First());
        var used = new HashSet<string>(StringComparer.Ordinal);

        object Button(DeckButton b)
        {
            string label = b.Label;
            string icon = "";
            string img = "";
            string glyph = "zap";
            bool missing = false;

            if (b.Icon.StartsWith("img:", StringComparison.Ordinal)) img = LocalIconUrl(_ctx.Icons.GetCustomIconUrl(b.Icon));
            else if (b.Icon != "auto") icon = b.Icon;

            switch (b.Kind)
            {
                case "binding":
                    if (bindings.TryGetValue(b.BindingId, out var binding))
                    {
                        if (label.Length == 0) label = BindingName(binding);
                        glyph = Glyph(binding.Action);
                        if (b.Icon == "auto")
                        {
                            string own = string.IsNullOrEmpty(binding.Icon) ? "auto" : binding.Icon;
                            if (own.StartsWith("img:", StringComparison.Ordinal)) img = LocalIconUrl(_ctx.Icons.GetCustomIconUrl(own));
                            else if (own != "auto" && !LegacyEmojiIcons.Contains(own)) icon = own;
                            if (img.Length == 0 && icon.Length == 0) img = LocalIconUrl(SafeAutoIcon(binding));
                        }
                    }
                    else
                    {
                        missing = true;
                        glyph = "circle-alert";
                        if (label.Length == 0) label = "Missing shortcut";
                    }
                    break;
                case "action":
                    glyph = Glyph(new ActionConfig { Type = b.ActionType, Target = b.ActionTarget });
                    if (b.Icon == "auto")
                    {
                        try { img = LocalIconUrl(_ctx.Icons.GetAutoIconUrl(b.ActionType, b.ActionTarget, fetchIfMissing: false)); }
                        catch { img = ""; }
                    }
                    if (label.Length == 0) label = b.ActionTarget.Length > 0 ? b.ActionTarget : b.ActionType;
                    break;
                case "folder":
                    glyph = "folder";
                    if (label.Length == 0) label = deck.Pages.FirstOrDefault(p => p.Id == b.FolderId)?.Name ?? "Folder";
                    break;
                case "power":
                    glyph = PowerGlyph(b.Power);
                    if (label.Length == 0) label = RemotePower.Describe(b.Power);
                    break;
            }
            if (icon.Length > 0) used.Add(icon);
            return new
            {
                id = b.Id,
                slot = b.Slot,
                label,
                kind = b.Kind,
                color = b.Color,
                icon,
                img,
                glyph,
                folderId = b.FolderId,
                power = b.Power,
                delay = b.Delay,
                missing
            };
        }

        var pages = deck.Pages.Select(p => new
        {
            id = p.Id,
            name = p.Name,
            folder = p.Folder,
            buttons = p.Buttons.Select(Button).ToList()
        }).ToList();

        return new
        {
            cols = deck.Cols,
            rows = deck.Rows,
            showAll = _settings.DeckShowAll,
            pages,
            icons = _settings.DeckIcons.Where(kv => used.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value)
        };
    }

    private static string PowerGlyph(string action) => action switch
    {
        "shutdown" => "power",
        "restart" => "refresh-cw",
        "sleep" => "moon",
        "hibernate" => "hard-drive",
        "lock" => "lock",
        "logoff" => "log-out",
        "cancel" => "ban",
        _ => "power"
    };

    /// <summary>A deck button was tapped on the phone. Only buttons configured on the PC can run.</summary>
    public async Task<string?> PressDeckAsync(string id)
    {
        try
        {
            var button = await _ctx.Dispatcher.InvokeAsync(() =>
                _settings.Deck.Pages.SelectMany(p => p.Buttons).FirstOrDefault(b => b.Id == id)).Task;
            if (button == null) return "This button no longer exists. Reload the page.";
            switch (button.Kind)
            {
                case "binding":
                    if (button.BindingId.Length == 0) return "No shortcut chosen for this button.";
                    return await _ctx.Dispatcher.InvokeAsync(() => _ctx.RunBinding(button.BindingId)).Task;
                case "action":
                    if (button.ActionType == "remote.power" && !_settings.PowerEnabled) return "Power controls are turned off on the PC.";
                    return await _ctx.Dispatcher.InvokeAsync(() => _ctx.RunAction(button.ActionType, button.ActionTarget, button.Label)).Task;
                case "power":
                    return await PowerAsync(button.Power, button.Delay, remote: false);
                case "folder":
                    return null; // The phone opens the folder itself.
                default:
                    return "Unknown button.";
            }
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}
