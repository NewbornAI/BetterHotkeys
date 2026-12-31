// The buildings bar (BuildingsBar, prototype): above the left end of the unit bar, one small picture per type of
// building that produces, researches or resurrects, with how many you have (from 2 up) and one thin progress bar per
// building at work. A click selects every building of the type.
using System;
using System.Collections.Generic;
using System.Linq;
using KingArt.BattleLib.Entities;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BetterHotkeys;

public static class BuildingsBar
{
    internal static readonly Color Back = new(0.04f, 0.045f, 0.05f, 0.88f), Edge = new(0.36f, 0.34f, 0.30f, 1f),
        Gold = new(0.85f, 0.66f, 0.30f, 1f), Bright = new(0.93f, 0.91f, 0.86f, 1f), Busy = new(0.35f, 0.85f, 0.45f, 1f);

    private static GameObject _root;
    private static Transform _row;
    private static TMP_FontAsset _font;
    private static string _shown;
    private static float _next;

    internal static void ResetBattle() { if (_root != null) Object.Destroy(_root); _root = null; _shown = null; _next = 0; }

    private sealed class Tile
    {
        public string Type;
        public List<int> Ids;
        public bool Selected;
        /// <summary>The progress of each one at work.</summary>
        public List<float> Making;
    }

    private static List<Tile> Read()
    {
        var selected = Buildings.Selected().ToHashSet();
        var researchers = ResearchPlans.Offers().Select(x => x.building).ToHashSet();
        return GlobalHotkeys.OwnEntities(EntityType.Structure)
            .Where(e => Buildings.Producer(e) != null || Buildings.Restorer(e) != null || researchers.Contains(e))
            .GroupBy(e => UnitCatalog.ProfileOf(GameState.EntityIdentifier(e)) ?? "?")
            .OrderBy(g => g.Key.Contains("_hq") ? 0 : 1).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new Tile
            {
                Type = g.Key, Ids = g.OrderBy(e => e).ToList(), Selected = g.Any(selected.Contains),
                Making = g.OrderBy(e => e).Select(Buildings.Making).Where(m => m != null).Select(m => m.Value).ToList(),
            }).ToList();
    }

    internal static string Text() => _root == null || !_root.activeSelf ? "" : _shown;

    /// <summary>Four times a second: redrawn when what it shows changed.</summary>
    internal static void Tick()
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 0.25f;
        if (Engine.Profile.UnfairOff || !Engine.Profile.BuildingsBar) { if (_root != null) ResetBattle(); return; }
        var tiles = Read();
        // Redrawn when a tile changes; the progress bars alone only move.
        var text = string.Join(" | ", tiles.Select(t => $"{(t.Selected ? "*" : "")}{t.Type} x{t.Ids.Count} ({string.Join(",", t.Ids)}){(t.Making.Count > 0 ? $" {t.Making.Count} at work" : "")}"));
        if (_root == null || text != _shown) { _shown = text; Draw(tiles); Plugin.Dbg($"Buildings bar: {text}"); }
        var i = 0;
        foreach (var m in tiles.SelectMany(t => t.Making)) if (i < Fills.Count && Fills[i++] is { } f) f.anchorMax = new Vector2(m, 1);
    }

    private static readonly List<RectTransform> Fills = new();

    // The game's HUD: it fades out, then is switched off (pause menu, cutscenes, end of the match...).
    private static KingArt.UI.Views.InGameHudView _hud;
    private static CanvasGroup _hudFade, _fade;
    private static bool _hudFound;

    private const float FadeSeconds = 0.15f;
    private static float _alpha;

    /// <summary>Every frame: the bar comes and goes with the game's HUD. The game slides its unit bar off the screen; ours
    /// stays where it is and fades out as soon as that starts, and back in once the unit bar is at rest again.</summary>
    internal static void Show(bool on)
    {
        if (_root == null) return;
        var hud = on && (!_hudFound || (_hud != null && _hud.gameObject.activeInHierarchy));
        var target = !hud || !Place() ? 0 : _hudFade == null ? 1 : _hudFade.alpha;
        _alpha = hud ? Mathf.MoveTowards(_alpha, target, Time.unscaledDeltaTime / FadeSeconds) : 0;
        if (_root.activeSelf != _alpha > 0) _root.SetActive(_alpha > 0);
        if (_fade.alpha != _alpha) _fade.alpha = _alpha;
    }

    private static RectTransform _unitBar;
    private static CanvasScaler _scaler;
    private static readonly Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3> Corners = new(4);
    private static float _bottom;

    // From the unit bar's top left corner: past the decoration at its end, and down on its frame's edge (the game's HUD
    // is drawn over ours). Lengths are for 1920 x 1080 with small UI.
    // The Necrons' frame is a little lower than the others'.
    private const float Right = -12;
    private static float _up = -3;

    /// <summary>On the game's unit bar and at its scale, both read from the bar itself: they follow the game's UI size
    /// setting and the screen's size and shape. False while the unit bar is moving or off the screen.</summary>
    private static bool Place()
    {
        float k = Screen.height / 1080f, left = Screen.width / 2f - 510 * k, top = 112 * k; // no unit bar found: where it usually is
        if (_unitBar != null && _unitBar.rect.height > 0)
        {
            _unitBar.GetWorldCorners(Corners); // in pixels: the HUD's canvas is an overlay
            Vector3 low = Corners[0], high = Corners[1];
            var moving = Mathf.Abs(low.y - _bottom) > 0.25f;
            _bottom = low.y;
            if (moving || low.y < (low.y - high.y) * 0.1f) return false;
            var scale = (high.y - low.y) / _unitBar.rect.height / 0.31875f;
            if (scale > 0.1f) { k = scale; left = low.x; top = high.y; }
        }
        var at = new Vector2(left / k + Right, top / k + _up);
        var row = _row.GetComponent<RectTransform>();
        if (Mathf.Abs(_scaler.scaleFactor - k) < 0.001f && (row.anchoredPosition - at).sqrMagnitude < 0.01f) return true;
        _scaler.scaleFactor = k;
        row.anchoredPosition = at;
        Plugin.Dbg($"Buildings bar: scale {k:0.###} at {at.x * k:0},{at.y * k:0} on {Screen.width} x {Screen.height}{(_unitBar == null ? " (unit bar not found)" : "")}");
        return true;
    }

    private static void Draw(List<Tile> tiles)
    {
        if (_root == null)
        {
            if (_font == null) _font = Resources.FindObjectsOfTypeAll<TMP_FontAsset>().FirstOrDefault(f => f != null && f.name == "Saira-Regular SDF");
            _root = new GameObject("BetterHotkeysBuildings");
            var canvas = _root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1;
            _scaler = _root.AddComponent<CanvasScaler>();
            _scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize; // Place sets the scale
            _root.AddComponent<GraphicRaycaster>();
            _fade = _root.AddComponent<CanvasGroup>();
            _fade.alpha = _alpha = 0; // Show places it and fades it in
            _hud = Object.FindObjectOfType<KingArt.UI.Views.InGameHudView>(true);
            _hudFound = _hud != null;
            _hudFade = _hudFound ? _hud.GetComponent<CanvasGroup>() : null;
            _unitBar = _hudFound ? _hud.GetComponentsInChildren<RectTransform>(true).Where(t => t.name == "UnitBar")
                .OrderByDescending(t => t.gameObject.activeInHierarchy).FirstOrDefault() : null;
            _up = _unitBar != null && _unitBar.parent.name.EndsWith("_NEC") ? -4 : -3;
            if (!_hudFound) Plugin.Dbg("Buildings bar: the game's HUD was not found, the bar stays shown.");
            var row = new GameObject("Row", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
            row.transform.SetParent(_root.transform, false);
            var r = row.GetComponent<RectTransform>();
            r.anchorMin = r.anchorMax = r.pivot = Vector2.zero;
            var h = row.AddComponent<HorizontalLayoutGroup>();
            h.spacing = 3; h.childControlWidth = h.childControlHeight = true;
            h.childForceExpandWidth = h.childForceExpandHeight = false;
            h.childAlignment = TextAnchor.LowerLeft;
            var fit = row.AddComponent<ContentSizeFitter>();
            fit.horizontalFit = fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _row = row.transform;
        }
        for (var i = _row.childCount - 1; i >= 0; i--) Object.Destroy(_row.GetChild(i).gameObject);
        Fills.Clear();
        foreach (var t in tiles) DrawTile(t);
    }

    private const float Side = 34;

    private static void DrawTile(Tile t)
    {
        var tile = Box(_row, t.Selected ? Gold : Edge); // the frame: 1 px around the picture
        var le = tile.gameObject.AddComponent<LayoutElement>();
        le.preferredWidth = le.preferredHeight = Side;
        var b = tile.gameObject.AddComponent<Button>();
        b.targetGraphic = tile.GetComponent<Image>();
        var nav = b.navigation; nav.mode = Navigation.Mode.None; b.navigation = nav; // keys never move to it
        var ids = t.Ids;
        b.onClick.AddListener((UnityAction)(() => { try { Buildings.SelectAll(ids); _next = 0; } catch (Exception e) { Plugin.L.LogError(e); } }));
        Inside(Box(tile, Back), 1);
        var sprite = Editor.Icon(UnitCatalog.Get(t.Type)?.Portrait);
        if (sprite != null) Inside(Box(tile, Color.white, sprite), 1);
        if (t.Ids.Count > 1)
        {
            var plate = Box(tile, new Color(0, 0, 0, 0.8f));
            Set(plate, new Vector2(1, 1), new Vector2(1, 1), new Vector2(-14, -16), new Vector2(-1, -1));
            Text(plate, t.Ids.Count.ToString(), 13);
        }
        for (var i = 0; i < t.Making.Count; i++)
        {
            float w = 1f / t.Making.Count, gap = t.Making.Count > 1 ? 0.5f : 0;
            var back = Box(tile, new Color(0, 0, 0, 0.85f));
            Set(back, new Vector2(i * w, 0), new Vector2((i + 1) * w, 0), new Vector2(i == 0 ? 1 : gap, 1), new Vector2(i == t.Making.Count - 1 ? -1 : -gap, 5));
            var fill = Box(back, Busy);
            Set(fill, Vector2.zero, new Vector2(t.Making[i], 1), Vector2.zero, Vector2.zero);
            Fills.Add(fill);
        }
        foreach (var img in tile.GetComponentsInChildren<Image>()) if (img.transform != tile) img.raycastTarget = false;
    }

    internal static void Set(RectTransform r, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
    {
        r.anchorMin = aMin; r.anchorMax = aMax; r.offsetMin = oMin; r.offsetMax = oMax;
    }

    internal static void Inside(RectTransform r, float margin) => Set(r, Vector2.zero, Vector2.one, new Vector2(margin, margin), new Vector2(-margin, -margin));

    private static void Text(Transform parent, string text, float size)
    {
        var go = new GameObject("Count", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var l = go.AddComponent<TextMeshProUGUI>();
        if (_font != null) l.font = _font;
        l.text = text; l.fontSize = size; l.color = Bright; l.fontStyle = FontStyles.Bold;
        l.alignment = TextAlignmentOptions.Center; l.raycastTarget = false; l.enableWordWrapping = false;
        Inside(l.rectTransform, 0);
    }

    internal static RectTransform Box(Transform parent, Color color, Sprite sprite = null)
    {
        var go = new GameObject("Box", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = color;
        if (sprite != null) { img.sprite = sprite; img.preserveAspect = true; }
        return go.GetComponent<RectTransform>();
    }
}
