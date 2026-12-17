using Godot;

namespace SpireCoach;

// The on-screen panel and the badges stuck to cards. Built from plain Godot controls, so the mod
// needs no scene files.
public static class CoachUi
{
    private const float Width = 360;

    private static CanvasLayer? _layer;
    private static PanelContainer? _panel;
    private static Label? _title;
    private static RichTextLabel? _text;
    private static readonly List<Label> BadgeLabels = new();
    private static List<Badge> _badges = new();
    private static string _shown = "";
    private static bool _hotkeyDown;
    private static bool _dragging;

    public static bool Visible { get; private set; } = true;

    public static void Create(Node root)
    {
        Visible = CoachSettings.Current.Visible;
        _layer = new CanvasLayer { Layer = 60, Name = "SpireCoach" };
        _panel = new PanelContainer
        {
            Position = new Vector2(CoachSettings.Current.X, CoachSettings.Current.Y),
            CustomMinimumSize = new Vector2(Width, 0),
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.07f, 0.08f, 0.11f, 0.88f), BorderColor = new Color("C9A860"),
            BorderWidthLeft = 2, BorderWidthTop = 2, BorderWidthRight = 2, BorderWidthBottom = 2,
            CornerRadiusTopLeft = 8, CornerRadiusTopRight = 8, CornerRadiusBottomLeft = 8, CornerRadiusBottomRight = 8,
            ContentMarginLeft = 14, ContentMarginRight = 14, ContentMarginTop = 8, ContentMarginBottom = 10
        });
        VBoxContainer rows = new() { MouseFilter = Control.MouseFilterEnum.Ignore };
        // Only the title takes the mouse (for dragging), so the rest never blocks clicks on the game.
        _title = new Label { MouseFilter = Control.MouseFilterEnum.Stop, TooltipText = $"Drag to move. {CoachSettings.Current.Hotkey} hides the coach." };
        _title.AddThemeColorOverride("font_color", new Color("F0CF7A"));
        _title.AddThemeFontSizeOverride("font_size", 22);
        _title.GuiInput += OnTitleInput;
        _text = new RichTextLabel
        {
            BbcodeEnabled = true, FitContent = true, ScrollActive = false, MouseFilter = Control.MouseFilterEnum.Ignore,
            CustomMinimumSize = new Vector2(Width - 28, 0), AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _text.AddThemeFontSizeOverride("normal_font_size", 18);
        _text.AddThemeFontSizeOverride("bold_font_size", 18);
        rows.AddChild(_title);
        rows.AddChild(_text);
        _panel.AddChild(rows);
        _layer.AddChild(_panel);
        root.AddChild(_layer);
    }

    public static void Show(Advice? advice)
    {
        if (_panel == null || _title == null || _text == null)
        {
            return;
        }
        bool any = advice != null && (advice.Lines.Count > 0 || advice.Title.Length > 0);
        _panel.Visible = any;
        _badges = any && CoachSettings.Current.Badges ? advice!.Badges : new List<Badge>();
        string content = any ? advice!.Title + "\n" + string.Join("\n", advice.Lines) : "";
        if (content != _shown)
        {
            _shown = content;
            if (any)
            {
                _title.Text = advice!.Title;
                _text.Text = string.Join("\n", advice.Lines);
                // Shrink back after a longer message.
                _panel.Size = new Vector2(Width, 0);
            }
        }
        FollowAnchors();
    }

    // Badges follow their card every frame, since cards move when hovered or drawn.
    public static void FollowAnchors()
    {
        if (_layer == null)
        {
            return;
        }
        for (int i = 0; i < Math.Max(BadgeLabels.Count, _badges.Count); i++)
        {
            if (i >= BadgeLabels.Count)
            {
                BadgeLabels.Add(NewBadge());
                _layer.AddChild(BadgeLabels[i]);
            }
            Label label = BadgeLabels[i];
            if (i >= _badges.Count || !GodotObject.IsInstanceValid(_badges[i].Anchor) || !_badges[i].Anchor.IsVisibleInTree())
            {
                label.Visible = false;
                continue;
            }
            Badge badge = _badges[i];
            label.Text = badge.Text;
            label.AddThemeColorOverride("font_color", badge.Color);
            label.ResetSize();
            Transform2D at = badge.Anchor.GetGlobalTransformWithCanvas();
            // Cards are drawn around their position; buttons and slots from their top-left corner.
            Vector2 center = at * new Vector2(badge.Anchor.Size.X / 2, 0);
            label.Position = center + badge.Offset * at.Scale.Y - new Vector2(label.Size.X / 2, label.Size.Y / 2);
            label.Visible = true;
        }
    }

    public static void HandleHotkey()
    {
        bool down = Input.IsKeyPressed(CoachSettings.Current.HotkeyCode);
        if (down && !_hotkeyDown)
        {
            Visible = !Visible;
            CoachSettings.Current.Visible = Visible;
            CoachSettings.Save();
        }
        _hotkeyDown = down;
    }

    private static Label NewBadge()
    {
        Label label = new() { MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false, ZIndex = 1 };
        label.AddThemeFontSizeOverride("font_size", 24);
        label.AddThemeConstantOverride("outline_size", 6);
        label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0));
        label.AddThemeStyleboxOverride("normal", new StyleBoxFlat
        {
            BgColor = new Color(0.07f, 0.08f, 0.11f, 0.9f), ContentMarginLeft = 10, ContentMarginRight = 10, ContentMarginTop = 1, ContentMarginBottom = 1,
            CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6
        });
        return label;
    }

    private static void OnTitleInput(InputEvent e)
    {
        if (_panel == null)
        {
            return;
        }
        if (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
        {
            _dragging = button.Pressed;
            if (!_dragging)
            {
                CoachSettings.Current.X = _panel.Position.X;
                CoachSettings.Current.Y = _panel.Position.Y;
                CoachSettings.Save();
            }
        }
        else if (_dragging && e is InputEventMouseMotion motion)
        {
            Vector2 limit = _panel.GetViewportRect().Size - new Vector2(80, 40);
            _panel.Position = (_panel.Position + motion.Relative).Clamp(Vector2.Zero, limit);
        }
    }
}
