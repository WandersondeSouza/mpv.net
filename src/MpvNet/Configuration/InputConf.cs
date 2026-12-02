
using MpvNet.Help;

namespace MpvNet;

public class InputConf
{
    const int CurrentMenuUpdateVersion = 2;

    string? _path;

    public InputConf(string path) { Path = path; }

    public string Content { get; set; } = "";

    public string Path {
        get => _path ?? "";
        set {
            if (_path != value)
            {
                _path = value;
                Content = File.Exists(_path) ? FileHelp.ReadTextFile(_path) : "";
            }
        }
    }

    public bool HasMenu => Content.Contains(App.MenuSyntax + " ");

    public (List<Binding> menuBindings, List<Binding>? confBindings) GetBindings()
    {
        var confbindings = InputHelp.Parse(Content);

        if (HasMenu)
        {
            var menuBindings = new List<Binding>(confbindings);
            PreserveCoreMenuItems(menuBindings);
            return (menuBindings, confbindings);
        }

        var defaultBindings = InputHelp.GetDefaults();

        foreach (Binding defaultBinding in defaultBindings)
        {
            foreach (Binding confBinding in confbindings)
            {
                if (defaultBinding.Input == confBinding.Input &&
                    defaultBinding.Command != confBinding.Command)
                {
                    defaultBinding.Input = "";
                }
            }
        }

        foreach (Binding defaultBinding in defaultBindings)
        {
            foreach (Binding confBinding in confbindings)
            {
                if (defaultBinding.Command == confBinding.Command &&
                    (defaultBinding.Command != "script-message-to mpvnet play-pause" ||
                     (defaultBinding.IsMenu && !defaultBindings.Any(binding => !binding.IsMenu &&
                        binding.Input == confBinding.Input && binding.Command == confBinding.Command))))
                    defaultBinding.Input = confBinding.Input;
            }
        }

        return (defaultBindings, confbindings);
    }

    static void PreserveCoreMenuItems(List<Binding> menuBindings)
    {
        string[] requiredCommands =
        [
            "script-message-to mpvnet open-files",
            "script-message-to mpvnet copy-playback-diagnostics",
            "script-message-to mpvnet show-about"
        ];

        foreach (Binding defaultBinding in InputHelp.GetDefaults())
        {
            if (!defaultBinding.IsMenu)
                continue;

            bool required = false;

            foreach (string requiredCommand in requiredCommands)
            {
                if (defaultBinding.Command == requiredCommand)
                {
                    required = true;
                    break;
                }
            }

            if (!required)
                continue;

            bool exists = false;

            foreach (Binding binding in menuBindings)
            {
                if (binding.IsMenu && binding.Command == defaultBinding.Command)
                {
                    exists = true;
                    break;
                }
            }

            if (!exists)
                menuBindings.Add(defaultBinding);
        }
    }

    public string GetContent()
    {
        if (HasMenu)
        {
            try
            {
                if (App.Settings.MenuUpdateVersion != CurrentMenuUpdateVersion)
                {
                    string updatedContent = UpdateContent(Content);

                    if (updatedContent != Content)
                    {
                        File.Copy(Path, Path + ".backup", true);
                        FileHelp.WriteAllTextAtomic(Path, Content = updatedContent);
                    }

                    App.Settings.MenuUpdateVersion = CurrentMenuUpdateVersion;
                }
            }
            catch (Exception ex)
            {
                Terminal.WriteError("Failed to update menu." + BR + ex.Message);
            }

            return Content;
        }
        else
        {
            var defaults = InputHelp.GetDefaults();
            var removed = new List<Binding>();
            var conf = InputHelp.Parse(Content);

            foreach (Binding defaultBinding in defaults)
            {
                foreach (Binding confBinding in conf)
                {
                    if (defaultBinding.Command == confBinding.Command &&
                        defaultBinding.Comment == confBinding.Comment &&
                        (defaultBinding.Command != "script-message-to mpvnet play-pause" ||
                         defaultBinding.IsMenu || defaultBinding.Input == confBinding.Input))
                    {
                        defaultBinding.Input = confBinding.Input;
                        removed.Add(confBinding);
                    }
                }
            }

            foreach (Binding binding in removed)
            {
                conf.Remove(binding);
            }

            defaults.AddRange(conf);
            return InputHelp.ConvertToString(defaults);
        }
    }

    internal static string UpdateContent(string content) => content
        .Replace("script-message mpv.net", "script-message-to mpvnet")
        .Replace("/docs/Manual.md", "/docs/manual.md")
        .Replace("https://github.com/stax76/mpv.net", "https://github.com/WandersondeSouza/mpv.net")
        .Replace("https://github.com/WandersondeSouza/mpv.net/blob/main/docs/", "https://github.com/WandersondeSouza/mpv.net/blob/master/docs/");
}
