// Several Resurrection Galleries selected (BuildingSelection "All"): the game's box shows the unit of the active
// gallery only. The other selected ones are added as small cards beside it, in Tab order around the active one:
// the next ones on its right, the previous ones on its left. A click makes that gallery the active one.
// The line "Select a unit type to resurrect" ends with a hint: Ctrl sets the unit in all of them.
using System;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BetterHotkeys;

public static class GalleryPicks
{
    private const float Width = 30, Height = 48, Gap = 4;
    private const int PerSide = 3; // what fits in the box

    private static GameObject _root;
    private static Transform _card;
    private static string _shown = "";
    private static float _next;
    private static readonly List<(int gallery, RectTransform bar, RectTransform fill)> Bars = new();

    /// <summary>What is shown, left to right, for the tests.</summary>
    internal static string Text() => _root != null && _root.activeInHierarchy ? _shown : "";

    internal static void ResetBattle()
    {
        if (_root != null) Object.Destroy(_root);
        _root = null; _card = null; _shown = ""; _next = 0; Bars.Clear();
        EndHint(); _line = null;
    }

    internal static void Tick()
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + 0.1f;
        var main = GameState.Selection?.MainSelection ?? -1;
        var all = !Engine.Profile.UnfairOff && Engine.Profile.AllBuildings ? Buildings.Selected().Where(b => Buildings.Restorer(b) != null).OrderBy(b => b).ToList() : new List<int>();
        var at = all.IndexOf(main);
        if (all.Count < 2 || at < 0) { if (_root != null || _hint != null) ResetBattle(); return; }
        if (_card == null)
        {
            var module = GameObject.Find("NecronRestorationModule"); // (active objects only)
            _card = module == null ? null : module.transform.Find("RestorationGroupContainer/ProductionUnit_Variant_NecronRestoration");
            if (_card == null) return;
            _line = module.transform.Find("ProductionSectionContainer/GenericBodyTextBlock")?.TryCast<RectTransform>();
            _title = _line == null ? null : _line.GetComponentInChildren<TextMeshProUGUI>(true);
        }
        Hint();
        // Left to right around the active one.
        var others = all.Count - 1;
        int right = Math.Min(PerSide, (others + 1) / 2), left = Math.Min(PerSide, others / 2);
        var row = new List<(int gallery, int place)>();
        for (var i = -left; i <= right; i++) if (i != 0) row.Add((all[((at + i) % all.Count + all.Count) % all.Count], i));
        var text = string.Join(" ", row.Select(x => $"{x.place}:#{x.gallery}={Buildings.Restores(x.gallery).unit ?? "nothing"}"));
        if (_root == null || text != _shown) { _shown = text; Draw(row); Plugin.Dbg($"Gallery picks: active #{main}; {text}"); }
        foreach (var (gallery, bar, fill) in Bars)
        {
            var p = Buildings.Making(gallery);
            if (bar.gameObject.activeSelf != p.HasValue) bar.gameObject.SetActive(p.HasValue);
            if (p.HasValue) fill.anchorMax = new Vector2(p.Value, 1);
        }
    }

    private static void Draw(List<(int gallery, int place)> row)
    {
        if (_root != null) Object.Destroy(_root);
        Bars.Clear();
        // Inside the game's card, so that it moves, scales and hides with the box.
        _root = new GameObject("BetterHotkeysGalleryPicks", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        _root.transform.SetParent(_card, false);
        _root.AddComponent<LayoutElement>().ignoreLayout = true;
        var center = new Vector2(0.5f, 0.5f);
        BuildingsBar.Set(_root.GetComponent<RectTransform>(), center, center, Vector2.zero, Vector2.zero);
        // The game draws its card at a scale of its own: sizes here are for a card 44 wide, as it shows at 1080p.
        const float half = 22;
        var scale = _card.Cast<RectTransform>().rect.width / (2 * half);
        _root.transform.localScale = new Vector3(scale, scale, 1);
        foreach (var (gallery, place) in row)
        {
            var card = BuildingsBar.Box(_root.transform, BuildingsBar.Edge);
            var x = Math.Sign(place) * (half + Gap + Width / 2 + (Math.Abs(place) - 1) * (Width + Gap));
            BuildingsBar.Set(card, center, center, new Vector2(x - Width / 2, -Height / 2), new Vector2(x + Width / 2, Height / 2));
            var b = card.gameObject.AddComponent<Button>();
            b.targetGraphic = card.GetComponent<Image>();
            var nav = b.navigation; nav.mode = Navigation.Mode.None; b.navigation = nav;
            b.onClick.AddListener((UnityAction)(() => { try { GameState.Selection.SetMainSelection(gallery); _next = 0; } catch (Exception e) { Plugin.L.LogError(e); } }));
            BuildingsBar.Inside(BuildingsBar.Box(card, new Color(0.04f, 0.045f, 0.05f, 1)), 1);
            var sprite = Editor.Icon(UnitCatalog.Get(Buildings.Restores(gallery).unit)?.Portrait);
            if (sprite != null) BuildingsBar.Inside(BuildingsBar.Box(card, Color.white, sprite), 1);
            var bar = BuildingsBar.Box(card, new Color(0, 0, 0, 0.85f));
            BuildingsBar.Set(bar, Vector2.zero, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-1, 5));
            var fill = BuildingsBar.Box(bar, BuildingsBar.Busy);
            BuildingsBar.Set(fill, Vector2.zero, new Vector2(0, 1), Vector2.zero, Vector2.zero);
            bar.gameObject.SetActive(false);
            Bars.Add((gallery, bar, fill));
            foreach (var img in card.GetComponentsInChildren<Image>(true)) if (img.transform != card) img.raycastTarget = false;
        }
    }

    private static RectTransform _line, _hint;
    private static TextMeshProUGUI _title, _ctrl, _all;
    private static Image _edge;
    private static string _hintFor;

    private static Vector4 _margin; // the game's own, put back with the hint gone

    private static void EndHint()
    {
        if (_hint != null) { Object.Destroy(_hint.gameObject); if (_title != null) _title.margin = _margin; }
        _hint = null; _hintFor = null;
    }

    /// <summary>For the tests: the hint as shown, and the room left between the game's text and it.</summary>
    internal static string HintText()
    {
        if (_hint == null || !_hint.gameObject.activeInHierarchy) return "none";
        return $"{_ctrl.text} {_all.text}{(_ctrl.color == BuildingsBar.Gold ? " (lit)" : "")}, room {(_hint.offsetMin.x + _line.rect.xMax - TextEnd()) / _title.fontSize:0.0}";
    }

    /// <summary>Where the game's text ends, in the line's own lengths.</summary>
    private static float TextEnd() => _line.InverseTransformPoint(_title.transform.TransformPoint(_title.textBounds.max)).x;

    /// <summary>At the right end of the line, in the game's own font: gold while Ctrl is held. The game's text, centred,
    /// moves over to the rest of the line. A long translation gets the short form, and wraps onto a second line if need be.</summary>
    private static void Hint()
    {
        if (_line == null || _title == null) return;
        var now = $"{_title.text} {_line.rect.width:0} {_title.fontSize:0.0} {_title.font?.name}";
        if (now != _hintFor)
        {
            EndHint();
            _hintFor = now;
            _margin = _title.margin;
            _title.ForceMeshUpdate();
            var size = _title.fontSize * 0.88f;
            float gap = size * 0.45f, side = size * 0.5f, room = _line.rect.width - _title.textBounds.size.x - 2 * side - size * 0.7f;
            var go = new GameObject("BetterHotkeysCtrlHint", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
            go.transform.SetParent(_line, false);
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            _hint = go.GetComponent<RectTransform>();
            var key = BuildingsBar.Box(_hint, BuildingsBar.Edge);
            _edge = key.GetComponent<Image>();
            BuildingsBar.Inside(BuildingsBar.Box(key, new Color(0.08f, 0.085f, 0.09f, 1)), size * 0.07f);
            _ctrl = Words(key, "Ctrl", size);
            var (full, brief) = I18n.AllGalleries();
            _all = Words(_hint, full, size);
            float keyWidth = _ctrl.preferredWidth + size * 0.7f, width = keyWidth + gap + _all.preferredWidth;
            if (width > room) { _all.text = brief; width = keyWidth + gap + _all.preferredWidth; }
            var half = size * 0.68f;
            BuildingsBar.Set(_hint, new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(-side - width, -half), new Vector2(-side, half));
            BuildingsBar.Set(key, Vector2.zero, new Vector2(0, 1), Vector2.zero, new Vector2(keyWidth, 0));
            BuildingsBar.Set(_all.rectTransform, Vector2.zero, Vector2.one, new Vector2(keyWidth + gap, 0), Vector2.zero);
            foreach (var g in go.GetComponentsInChildren<Graphic>(true)) g.raycastTarget = false;
            _title.margin = _margin + new Vector4(0, 0, width + side, 0);
            _title.ForceMeshUpdate();
            var fits = width <= room || (_title.textInfo.lineCount == 2 && _title.textBounds.size.x + width + 2 * side <= _line.rect.width);
            if (!fits) { _title.margin = _margin; _title.ForceMeshUpdate(); }
            go.SetActive(fits);
            Plugin.Dbg($"Gallery card: the Ctrl hint {(fits ? $"\"{_all.text}\"" : "has no room")} ({width:0} of {room:0}, {_title.textInfo.lineCount} line(s)).");
        }
        var held = UnityEngine.InputSystem.Keyboard.current?.ctrlKey.isPressed == true;
        var color = held ? BuildingsBar.Gold : _title.color;
        if (_ctrl.color != color) { _ctrl.color = _all.color = color; _edge.color = held ? BuildingsBar.Gold : BuildingsBar.Edge; }
    }

    private static TextMeshProUGUI Words(Transform parent, string text, float size)
    {
        var go = new GameObject("Text", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var l = go.AddComponent<TextMeshProUGUI>();
        l.font = _title.font; l.fontSize = size; l.enableWordWrapping = false; l.overflowMode = TextOverflowModes.Overflow;
        l.alignment = TextAlignmentOptions.Center; l.text = text;
        BuildingsBar.Inside(l.rectTransform, 0);
        return l;
    }
}
