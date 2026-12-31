// The editor's texts in the game's text language (no setting of its own: it always follows the game).
// A text the game itself has (its Controls menu, HUD titles, buttons) comes from the game's localization (Loca),
// in whatever language the game shows; only the mod's own texts, which the game has no string for, are translated
// here (Traditional Chinese, Korean, French). Unknown texts stay in English.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace BetterHotkeys;

public static class I18n
{
    /// <summary>Test-only: a game text language id to use instead of the game's (the game can't be switched from
    /// a test). Game terms still come from the game's loaded text.</summary>
    internal static string TestGameLanguage;

    public static bool IsEnglish(string s) => !string.IsNullOrWhiteSpace(s) &&
        (string.Equals(s.Trim(), "english", StringComparison.OrdinalIgnoreCase) || string.Equals(s.Trim(), "en", StringComparison.OrdinalIgnoreCase) ||
         s.Trim().StartsWith("en-", StringComparison.OrdinalIgnoreCase) || s.Trim().StartsWith("en_", StringComparison.OrdinalIgnoreCase));

    public static bool IsChinese(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        if (t.Contains("繁體", StringComparison.Ordinal) || t.Contains("正體", StringComparison.Ordinal)) return true;
        if (string.Equals(t, "traditional chinese", StringComparison.OrdinalIgnoreCase)) return true;
        var code = t.ToLowerInvariant().Replace("-", "").Replace("_", "");
        return code.StartsWith("zh") && (code.Contains("tw") || code.Contains("hant") || code.Contains("hk") || code.Contains("mo") || code.Contains("cht"));
    }

    public static bool IsKorean(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        if (t.Contains("한국", StringComparison.Ordinal) || string.Equals(t, "korean", StringComparison.OrdinalIgnoreCase)) return true;
        var code = t.ToLowerInvariant().Replace("-", "").Replace("_", "");
        return code == "ko" || code == "kor" || code.StartsWith("kokr", StringComparison.Ordinal);
    }

    public static bool IsFrench(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        var t = s.Trim();
        if (t.Contains("français", StringComparison.OrdinalIgnoreCase) || string.Equals(t, "french", StringComparison.OrdinalIgnoreCase)) return true;
        var code = t.ToLowerInvariant().Replace("-", "").Replace("_", "");
        return code == "fr" || code == "fra" || code == "fre" || (code.StartsWith("fr", StringComparison.Ordinal) && code.Length == 4);
    }

    private static string _gameLang;
    private static float _gameLangAt;
    private static float _gameLangCheckedAt;

    /// <summary>The game's own text language id.</summary>
    private static string GameLanguageId()
    {
        if (TestGameLanguage != null) return TestGameLanguage;
        var now = UnityEngine.Time.realtimeSinceStartup;
        if (now < _gameLangAt) return _gameLang;
        _gameLangAt = now + 1f;
        string id = null;
        try { id = Loca.CurrentLanguageId; } catch { /* not loaded */ }
        if (id == null)
        {
            try
            {
                var sys = UnityEngine.Application.systemLanguage;
                if (sys == UnityEngine.SystemLanguage.ChineseTraditional) id = "zh-Hant";
                else if (sys == UnityEngine.SystemLanguage.ChineseSimplified) id = "zh-Hans";
                else if (sys == UnityEngine.SystemLanguage.Korean) id = "ko-KR";
                else if (sys == UnityEngine.SystemLanguage.French) id = "fr-FR";
            }
            catch { /* no system language */ }
        }
        _gameLang = id;
        _gameLangCheckedAt = now;
        return id;
    }

    /// <summary>True when the game shows its text in Traditional Chinese (the mod's own texts follow).</summary>
    public static bool Chinese
    {
        get
        {
            if (TestGameLanguage != null) return IsChinese(TestGameLanguage);
            return IsChinese(GameLanguageId()) || (Loca.CurrentLanguageName != null && (Loca.CurrentLanguageName.Contains("繁體") || Loca.CurrentLanguageName.Contains("Traditional", StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>True when the game shows its text in Korean (the mod's own texts follow).</summary>
    public static bool Korean
    {
        get
        {
            if (TestGameLanguage != null) return IsKorean(TestGameLanguage);
            return IsKorean(GameLanguageId()) || (Loca.CurrentLanguageName != null && (Loca.CurrentLanguageName.Contains("한국") || Loca.CurrentLanguageName.Contains("Korean", StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>True when the game shows its text in French (the mod's own texts follow).</summary>
    public static bool French
    {
        get
        {
            if (TestGameLanguage != null) return IsFrench(TestGameLanguage);
            return IsFrench(GameLanguageId()) || (Loca.CurrentLanguageName != null && (Loca.CurrentLanguageName.Contains("Français", StringComparison.OrdinalIgnoreCase) || Loca.CurrentLanguageName.Contains("French", StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>The mod's active translation table, for logs and tests.</summary>
    public static string ActiveLanguage => Chinese ? "zh-Hant" : Korean ? "ko" : French ? "fr" : "en";

    private sealed class Locale
    {
        public Dictionary<string, string> Exact;
        public (Regex pattern, string replacement)[] Patterns;
        public (string en, string localized)[] Fragments;
    }

    private static Locale ActiveLocale() => Chinese ? ZhLocale : Korean ? KoLocale : French ? FrLocale : null;

    /// <summary>The hint on the gallery card (Ctrl sets the unit in all of them), in every language of the game as it
    /// stands among the game's own texts: the full form and a short one.</summary>
    public static (string full, string brief) AllGalleries()
    {
        var id = (GameLanguageId() ?? "").ToLowerInvariant();
        if (Chinese) return ("全部套用", "全部");
        return (id.Length < 2 ? "" : id.Substring(0, 2)) switch
        {
            "zh" => ("全部应用", "全部"),
            "de" => ("Alle", "Alle"),
            "fr" => ("Toutes", "Toutes"),
            "es" or "pt" => ("Todas", "Todas"),
            "it" => ("Tutte", "Tutte"),
            "pl" => ("Wszystkie", "Wszystkie"),
            "ru" => ("Все", "Все"),
            "tr" => ("Tümü", "Tümü"),
            "ja" => ("すべて", "すべて"),
            "ko" => ("모두", "모두"),
            _ => ("All galleries", "All"),
        };
    }

    /// <summary>The game isn't known to show English (game terms are then looked up in its own text).</summary>
    private static bool NotEnglish
    {
        get
        {
            var id = GameLanguageId();
            return !string.IsNullOrEmpty(id) && !IsEnglish(id);
        }
    }

    /// <summary>A text the game has, in the game's language: its loca keys, first found wins. Matched on the whole
    /// text, case ignored (headings pass their upper-case form).</summary>
    private static readonly Dictionary<string, string[]> GameTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Close"] = new[] { "button_close_text" },
        ["Clear"] = new[] { "button_clear_text" },
        ["Cancel"] = new[] { "button_cancel_text" },
        ["On"] = new[] { "on" },
        ["Off"] = new[] { "off" },
        ["Auto"] = new[] { "dropdown_auto_text" },
        ["Reset"] = new[] { "settings_control_reset_name" },
        ["Wargear"] = new[] { "upgrade_grid_title", "skills_and_upgrades_title" },
        ["Wargear menu"] = new[] { "tooltip_crusades_empty_upgrade_title" },
        ["Research"] = new[] { "production_grid_research_title" },
        ["Production"] = new[] { "production_grid_production_title" },
        ["Build Menu"] = new[] { "build_menu_grid_title", "settings_control_openbuildmenu_name" },
        ["Upgrade"] = new[] { "tooltip_upgrade_subtitle" },
        ["Retreat"] = new[] { "settings_control_order_slot_0_name" },
        ["Reinforce"] = new[] { "settings_control_order_slot_1_name" },
        ["Attack move"] = new[] { "settings_control_order_slot_2_name" },
        ["Halt"] = new[] { "settings_control_order_slot_3_name" },
        ["Attach"] = new[] { "tooltip_abi_attach_title" },
        ["Attach to hero"] = new[] { "settings_control_attachhero_name" },
        ["Melee / ranged"] = new[] { "settings_control_togglecombatstyle_name" },
        ["Aggressive stance"] = new[] { "tooltip_abi_stance_aggressive_title" },
        ["Defensive stance"] = new[] { "tooltip_abi_stance_defensive_title" },
        ["Keyboard layout"] = new[] { "setting_sub_category_hotkeys_name" },
        ["Control groups"] = new[] { "tutorial_controlgroups_title" },
        ["Faction"] = new[] { "multiplayer_lobby_faction_label" },
        ["Game"] = new[] { "game" },
    };

    /// <summary>The game's own text for a term it has, or null (English game, unknown term, text not loaded).</summary>
    public static string Game(string text)
    {
        if (string.IsNullOrEmpty(text) || !NotEnglish || !GameTerms.TryGetValue(text.Trim(), out var keys)) return null;
        return Loca.First(null, keys);
    }

    /// <summary>The editor's text in the game's language: the game's own string when it has one, else the active
    /// mod translation, else as is. A label with a styled tail ("Close  &lt;color…&gt;(Esc)…") translates its head
    /// and keeps the tail.</summary>
    public static string T(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var loc = ActiveLocale();
        var cut = text.IndexOf("  <", StringComparison.Ordinal);
        if (cut > 0)
        {
            var head = text.Substring(0, cut).TrimEnd();
            var shown = Game(head) ?? (loc != null && loc.Exact.TryGetValue(head, out var locHead) ? locHead : null);
            if (shown != null) return shown + (loc != null ? Fragmented(text.Substring(cut), loc) : text.Substring(cut));
        }
        if (Game(text) is { } game) return game;
        if (loc == null) return text;
        if (loc.Exact.TryGetValue(text, out var exact)) return exact;
        foreach (var (pattern, replacement) in loc.Patterns)
            if (pattern.IsMatch(text)) return pattern.Replace(text, replacement);
        return Fragmented(text, loc);
    }

    private static string Fragmented(string text, Locale loc)
    {
        foreach (var (en, localized) in loc.Fragments)
            if (text.Contains(en, StringComparison.Ordinal)) text = text.Replace(en, localized, StringComparison.Ordinal);
        return text;
    }

    private static (string en, string localized)[] SortFragments((string en, string localized)[] items) =>
        items.OrderByDescending(f => f.en.Length).ToArray();

    // The mod's own texts in Traditional Chinese, worded with the game's own vocabulary (戰甲 wargear, 能力 ability,
    // 附編 attach, 態勢 stance, 後備軍 reserve, 快速鍵 hotkey, 派系 faction). A text the game has is in GameTerms.
    private static readonly Locale ZhLocale = new()
    {
        Patterns = new[]
        {
            (new Regex(@"^(\d+) set$"), "$1 項設定"),
            (new Regex(@"^(\d+) changed$"), "已更改 $1 項"),
            (new Regex(@"^Ability (\d+)$"), "能力 $1"),
            (new Regex(@"^Attached (\d+)$"), "附編 $1"),
            (new Regex(@"^Plan (\d+)$"), "計畫 $1"),
            (new Regex(@"^(.+) only$"), "$1 專屬"),
            (new Regex(@"^M1 plans - M2 removes - (.+) buys$"), "左鍵計畫 - 右鍵移除 - $1 購買"),
        },
        Exact = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Window
            ["Global"] = "全域",
            ["GLOBAL"] = "全域",
            ["Close (Esc)"] = "關閉 (Esc)",
            ["REBIND KEY"] = "重新設定按鍵",
            ["RESET SETTINGS"] = "重設設定",
            ["Resets all settings to default. Are you sure ?"] = "這將把所有設定重設為預設值。確定要繼續嗎？",
            ["Yes"] = "是",
            ["No"] = "否",
            ["Listening…"] = "等待輸入…",
            ["modifier, key or side mouse button (Mouse 4 / 5)"] = "修飾鍵、按鍵或滑鼠側鍵（Mouse 4 / 5）",
            ["key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt)"] = "按鍵、滑鼠側鍵（Mouse 4 / 5）或組合鍵（Ctrl / Shift / Alt）",
            // Segments / options
            ["Default"] = "預設",
            ["Quick-cast"] = "快速施放",
            ["Click to confirm"] = "點擊確認",
            ["All units"] = "所有單位",
            ["Closest unit (to the target)"] = "最接近目標的單位",
            ["One unit per press (in turn)"] = "每次一個單位，依序輪流",
            ["Game default"] = "遊戲預設",
            ["Closest unit"] = "最近單位",
            ["All"] = "全部",
            // Units tab
            ["The game's unit data isn't loaded yet."] = "遊戲的單位資料尚未載入。",
            ["UNITS"] = "單位",
            ["BUILDINGS"] = "建築",
            ["   BUILDINGS"] = "   建築",
            ["Pick a unit or a building in the list (or select one in game) to edit its card."] = "在列表中選擇一個單位或建築（或在遊戲中選取一個）來編輯它的卡片。",
            ["Building"] = "建築",
            ["Click a button of the card."] = "點擊卡片上的一個按鈕。",
            ["Keys on this card"] = "此卡片的按鍵",
            ["ACTION"] = "動作",
            ["every unit"] = "所有單位",
            ["every building"] = "所有建築",
            ["This unit has no wargear."] = "此單位沒有戰甲。",
            ["WARGEAR PLAN"] = "戰甲計畫",
            ["UPGRADE PLAN"] = "升級計畫",
            ["Planned"] = "已計畫",
            ["Installed"] = "已安裝",
            ["no slot"] = "無欄位",
            ["unbound: set it in the Global tab"] = "未綁定：請在「全域」分頁設定",
            ["Plan 1 · 2 · 3"] = "計畫 1 · 2 · 3",
            ["Clear plan"] = "清除計畫",
            ["M1 plans - M2 removes - buy key unbound (Global tab)"] = "左鍵計畫 - 右鍵移除 - 購買鍵未綁定（全域分頁）",
            ["Research to buildings"] = "建築研究",
            ["Upgrades"] = "升級",
            ["Empty"] = "空",
            ["Structure"] = "建築",
            ["The game data has no build menu for this faction. Its keys are the same as every faction's:"] = "遊戲資料中沒有此派系的建造選單。其按鍵與所有派系相同：",
            ["Click a slot of the build menu."] = "點擊建造選單中的一個欄位。",
            ["No ability"] = "沒有能力",
            ["No slot offers it: the plan's key skips it."] = "沒有欄位提供它：計畫的按鍵會跳過它。",
            ["Ability"] = "能力",
            ["Hide"] = "隱藏",
            ["Show"] = "顯示",
            ["Go to ›"] = "前往 ›",
            ["no key"] = "無按鍵",
            ["now"] = "目前：",
            ["quick-cast"] = "快速施放",
            ["click to confirm"] = "點擊確認",
            // Inspector
            ["Hotkeys"] = "快速鍵",
            ["Cast mode"] = "施放模式",
            ["Auto-cast at spawn"] = "出生時自動施放",
            ["Ability multicast"] = "能力多重施放",
            ["Passive ability · no key"] = "被動能力 · 沒有按鍵",
            ["Weapon · no key"] = "武器 · 沒有按鍵",
            ["Reset to the game's key"] = "重設為遊戲按鍵",
            ["Reset to the slot's key"] = "重設為欄位按鍵",
            ["Reset to the place's key"] = "重設為該位置按鍵",
            ["Reset to the menu's key"] = "重設為選單按鍵",
            ["Upgrade place · every building"] = "升級位置 · 所有建築",
            ["Upgrade place · the game has no key"] = "升級位置 · 遊戲沒有按鍵",
            ["Wargear menu · every unit"] = "戰甲選單 · 所有單位",
            ["Wargear menu · the game has no key"] = "戰甲選單 · 遊戲沒有按鍵",
            ["Mod hotkey · every unit"] = "模組快速鍵 · 所有單位",
            ["This unit only"] = "僅此單位",
            ["Game command · every unit"] = "遊戲指令 · 所有單位",
            ["The game has no key for it"] = "遊戲沒有為它設定按鍵",
            // Global tab
            ["Default unit card"] = "預設單位卡",
            ["Game hotkeys"] = "遊戲快速鍵",
            ["Fair"] = "公平模式",
            ["Disable"] = "停用",
            // Hover tooltips
            ["Keep only custom key rebinds; turns off all automation, quick-cast, multicast, mod hotkeys, and the buildings bar. Defaults on in multiplayer."] = "僅保留自訂按鍵設定；關閉所有自動化、快速施放、多重施放、模組快速鍵與建築列。多人遊戲中預設開啟。",
            ["Reset all Better Hotkeys settings, overrides, plans, and game key rebinds back to defaults."] = "將所有 Better Hotkeys 設定、覆寫、計畫與遊戲按鍵重設為預設值。",
            ["Turn the mod completely off so the base game handles all hotkeys. Your saved settings are kept."] = "完全停用本模組，改由原版遊戲處理所有快速鍵。已儲存的設定會保留。",
            ["Selects the idle builder closest to your cursor (or all idle builders, depending on the default below). Double-tap centers the camera."] = "選取最接近游標的閒置建造者（或依下方預設選取全部閒置建造者）。連按兩次會將鏡頭置中。",
            ["Selects all combat units, leaving repair-capable builders out."] = "選取所有戰鬥單位，排除具備修復能力的建造者。",
            ["Deploys the first available squad from your reserve."] = "從後備軍中部署第一支可用小隊。",
            ["Buys all affordable planned upgrades and research in Plan 1 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "依序為所選小隊或建築購買計畫 1 中所有可負擔的升級與研究，直到資源不足為止。",
            ["Buys all affordable planned upgrades and research in Plan 2 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "依序為所選小隊或建築購買計畫 2 中所有可負擔的升級與研究，直到資源不足為止。",
            ["Buys all affordable planned upgrades and research in Plan 3 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "依序為所選小隊或建築購買計畫 3 中所有可負擔的升級與研究，直到資源不足為止。",
            ["Switches the selected squads directly to Aggressive stance without cycling."] = "直接將所選小隊切換為攻擊姿態，無需循環切換。",
            ["Switches the selected squads directly to Defensive stance without cycling."] = "直接將所選小隊切換為防禦姿態，無需循環切換。",
            ["Switches the selected squads directly to Hold Position stance without cycling."] = "直接將所選小隊切換為堅守陣地姿態，無需循環切換。",
            ["Hold this modifier and press an ability's key to toggle its auto-cast on or off for all selected squads."] = "按住此修飾鍵並按下技能鍵，即可為所有所選小隊切換該技能的自動施放。",
            ["Hold this modifier and press a control group key to remove the selected units from that group."] = "按住此修飾鍵並按下編隊鍵，即可將所選單位從該編隊移除。",
            ["Hold this modifier and press a control group key to automatically add future squads of the selected unit types to that group."] = "按住此修飾鍵並按下編隊鍵，往後生產的同類型單位將自動加入該編隊。",
            ["Layout used to display key names on badges and in the editor (Auto reads your OS keyboard layout)."] = "用於在徽章與編輯器中顯示按鍵名稱的鍵盤配置（自動模式會讀取系統配置）。",
            ["Automatically turns Reinforce auto-cast on for newly spawned squads."] = "新產出的小隊自動開啟增援自動施放。",
            ["Targeted abilities cast immediately at the cursor on keypress, without needing a left click."] = "指向性技能按下按鍵即立刻於游標處施放，無需左鍵確認。",
            ["Attack-move orders immediately at the cursor on keypress, without needing a left click."] = "按下按鍵即立刻於游標處下達攻擊移動指令，無需左鍵確認。",
            ["Controls whether casting an ability with multiple squads selected uses only the closest squad or lets the game cast with all."] = "控制選取多支小隊時施放技能僅由最接近游標的小隊施放，或交由遊戲讓全部小隊施放。",
            ["All, spread orders: building hotkeys select every matching building and spread production/orders across them. One at a time: cycles one building per press."] = "全部（分散指令）：建築快速鍵會選取所有同類建築並分散生產指令。一次一個：每次按鍵依序切換單一建築。",
            ["Shows a quick-access bar of your buildings on the HUD."] = "在介面上顯示建築快速選取列。",
            ["One per unit: adding a unit to a group removes it from others. Several per unit: a unit can belong to multiple control groups."] = "每單位一組：加入新編隊時會移出其他編隊。每單位多組：單一單位可同時屬於多個編隊。",
            ["Deploys reserve squads directly at the cursor position instead of waiting for a click."] = "直接於游標位置部署後備軍小隊，無需等待左鍵點擊。",
            ["When box-selecting both combat units and repair-capable builders, keeps only the combat units selected."] = "框選同時包含戰鬥單位與具修復能力的建造者時，僅保留戰鬥單位。",
            ["Choose whether the idle builder hotkey selects one builder per press (closest to cursor first) or all idle builders at once."] = "選擇閒置建造者快速鍵每次僅選取一名（優先最接近游標）或一次選取全部。",
            ["Repair-capable only excludes combat squads that can also construct (such as Ork Boyz); all builders includes them."] = "「僅限可修復者」會排除可建造的戰鬥小隊（如歐克小子）；「全部建造者」則會包含它們。",
            ["Writes extra diagnostic lines to BepInEx/LogOutput.log for troubleshooting."] = "在 BepInEx/LogOutput.log 寫入額外診斷資訊以便排錯。",
            ["Normal waits for a click to confirm targeted abilities; Quick casts immediately at the cursor on keypress."] = "一般模式需左鍵確認指向技能；快速模式按下按鍵即於游標處施放。",
            ["Automatically turns auto-cast on for this ability when the squad spawns."] = "小隊產出時自動為此技能開啟自動施放。",
            ["When multiple squads are selected: Off uses default game behavior, Closest casts with the squad nearest the cursor, All casts with every selected squad."] = "選取多支小隊時：關閉使用遊戲預設、最接近由最接近游標的小隊施放、全部則由每支所選小隊施放。",
            ["Upgrade and research plan bought in order (as far as resources allow) when you press the matching Buy upgrade plan hotkey."] = "按下對應的購買升級計畫快速鍵時，依序購買此計畫中的升級與研究（直到資源不足為止）。",
            ["Removes all items from this unit's current upgrade plan."] = "清除此單位目前升級計畫中的所有項目。",
            ["Reset to game's hotkeys"] = "重設為遊戲快速鍵",
            ["The game's keys aren't loaded yet (they are once a battle has started)."] = "遊戲按鍵尚未載入（開始戰鬥後才會載入）。",
            ["Game key"] = "遊戲按鍵",
            ["Mod hotkeys"] = "模組快速鍵",
            ["Open this editor"] = "開啟此編輯器",
            ["Select closest idle builder"] = "選取最接近游標的閒置建造者",
            ["Select all army"] = "選取全部軍隊",
            ["Deploy first reserve"] = "部署第一個後備軍",
            ["Buy upgrade plan"] = "購買升級計畫",
            ["Buy upgrade plan 2"] = "購買升級計畫 2",
            ["Buy upgrade plan 3"] = "購買升級計畫 3",
            ["Hold position"] = "固守位置",
            ["Mod modifiers"] = "模組修飾鍵",
            ["Auto-cast toggle"] = "自動施放切換",
            ["Remove from control group"] = "從控制群組移除",
            ["Control group modifiers"] = "控制群組修飾鍵",
            ["Create group"] = "建立控制群組",
            ["Add to group"] = "加入控制群組",
            ["Select Structure"] = "選擇建築",
            ["HQ"] = "總部",
            ["Auto-add unit type to control group"] = "自動將單位類型加入控制群組",
            ["Buildings"] = "建築",
            ["Defaults"] = "預設值",
            ["Melee / ranged (every unit)"] = "近戰／遠程（所有單位）",
            ["Attach to hero (every unit)"] = "附編單位（所有單位）",
            ["Auto-cast reinforcement at spawn"] = "出生時自動施放增援",
            ["Quick-cast by default"] = "預設快速施放",
            ["Quick-cast attack-move"] = "快速攻擊移動",
            ["Building keys select"] = "建築按鍵選取",
            ["One at a time"] = "一次一個",
            ["All, spread orders"] = "全部，並分配指令",
            ["Buildings bar"] = "建築列",
            ["selected"] = "已選取",
            ["Revert to game key"] = "還原為遊戲按鍵",
            ["Several per unit"] = "每個單位可加入多個",
            ["One per unit"] = "每個單位一個",
            ["Deploy reserve at the cursor"] = "在游標處部署後備軍",
            ["Box select leaves builders out"] = "框選時排除建造者",
            ["Idle builder hotkey"] = "閒置建造者快速鍵",
            ["all idle builders"] = "所有閒置建造者",
            ["one per press"] = "每次一個",
            ["Idle builders selected"] = "選取的閒置建造者",
            ["Detailed log"] = "詳細記錄",
            ["all builders"] = "所有建造者",
            ["repair-capable only"] = "僅可維修者",
            // Key capture
            ["Press the modifier, key or side mouse button (Mouse 4 / 5) now."] = "請按下修飾鍵、按鍵或滑鼠側鍵（Mouse 4 / 5）。",
            ["Press the key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt) now."] = "請按下按鍵、滑鼠側鍵（Mouse 4 / 5）或組合鍵（Ctrl / Shift / Alt）。",
            // Stats / tooltip section labels (the dynamic stat lines themselves stay in the game's language).
            ["Weapons (per squad, before armor)"] = "武器（每小隊，未計護甲）",
            ["Wargear weapons (per model)"] = "戰甲武器（每模型）",
            ["Hidden modifiers"] = "隱藏修正",
            ["Upkeep: "] = "維持費：",
            ["Damage per minute"] = "每分鐘傷害",
            ["Upgrade effects"] = "升級效果",
            ["System data"] = "系統資料",
            ["Simulation data"] = "模擬資料",
            ["Shared simulation data"] = "共用模擬資料",
            ["Weapon simulation data dict"] = "武器模擬資料",
            ["Veterancy simulation data"] = "老練度模擬資料",
            ["Charge refill cooldown"] = "充能恢復冷卻",
            ["Max health"] = "最大生命值",
            ["Needs: "] = "需求：",
            ["all targets"] = "所有目標",
            ["per hit"] = "每次命中",
            ["only while moving"] = "僅移動時",
            ["on hit: "] = "命中時：",
        },
        Fragments = SortFragments(new[]
        {
            ("): only one of each works", ")：每組只會生效一個"),
            ("key conflicts", "按鍵衝突"),
            ("several keys (change them in the game's Controls menu)", "多個按鍵（請在遊戲的控制選單中更改）"),
            ("Key conflicts (", "按鍵衝突 ("),
            ("KEY CONFLICT", "按鍵衝突"),
            ("both fire while a unit is selected", "選取單位時兩者都會觸發"),
            ("the game's key is off while it is set", "設定時遊戲按鍵停用"),
            ("both fire", "兩者都會觸發"),
            ("all fire", "全部都會觸發"),
            ("Game data · ", "遊戲資料 · "),
            ("Skills & upgrades · ", "能力與升級 · "),
            ("Orders · ", "指令 · "),
            (" only", " 專屬"),
            ("Tooltip · ", "提示 · "),
            ("<b>CONFLICT</b>", "<b>衝突</b>"),
            (" conflicts</color>", " 個衝突</color>"),
            (" conflict</color>", " 個衝突</color>"),
            (" changed</color>", " 項已更改</color>"),
            (" set</color>", " 項設定</color>"),
            (" · every building", " · 所有建築"),
            (" · every build menu", " · 所有建造選單"),
            (" · every unit", " · 所有單位"),
            (" · every faction", " · 所有派系"),
            (" · the game has no key", " · 遊戲沒有按鍵"),
            (" · passive", " · 被動"),
            (" (every unit's card)", "（所有單位的卡片）"),
            (" (every unit)", "（所有單位）"),
            (" build menu only)", " 建造選單專屬）"),
            (" only)", " 專屬）"),
            (" (auto)", "（自動）"),
            ("Key for building ", "建築按鍵："),
            ("Add key for ", "新增按鍵："),
            ("Key for ", "按鍵："),
            ("Plan ", "計畫 "),
            ("Press the ", "請按下"),
            (" now.", "。"),
            ("modifier, key or side mouse button (Mouse 4 / 5)", "修飾鍵、按鍵或滑鼠側鍵（Mouse 4 / 5）"),
            ("key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt)", "按鍵、滑鼠側鍵（Mouse 4 / 5）或組合鍵（Ctrl / Shift / Alt）"),
            ("Order slot ", "指令欄位 "),
            ("Research slot ", "研究欄位 "),
            ("Production slot ", "生產欄位 "),
            ("Build menu slot ", "建造選單欄位 "),
            ("Upgrade place", "升級位置"),
            ("Card slot", "卡片欄位"),
            ("Slot ", "欄位 "),
        }),
    };

    // The mod's own texts in Korean, worded with the game's own vocabulary (워기어 wargear, 능력 ability,
    // 합류 attach, 태세 stance, 제어 그룹 control group, 구조물 structure, 단축키 hotkey). A text the game has is in GameTerms.
    private static readonly Locale KoLocale = new()
    {
        Patterns = new[]
        {
            (new Regex(@"^(\d+) set$"), "$1개 설정됨"),
            (new Regex(@"^(\d+) changed$"), "$1개 변경됨"),
            (new Regex(@"^Ability (\d+)$"), "능력 $1"),
            (new Regex(@"^Attached (\d+)$"), "합류 $1"),
            (new Regex(@"^Plan (\d+)$"), "계획 $1"),
            (new Regex(@"^(.+) only$"), "$1 전용"),
            (new Regex(@"^M1 plans - M2 removes - (.+) buys$"), "좌클릭 계획 - 우클릭 제거 - $1 구매"),
        },
        Exact = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Window
            ["Global"] = "전역",
            ["GLOBAL"] = "전역",
            ["Close (Esc)"] = "닫기 (Esc)",
            ["REBIND KEY"] = "키 재설정",
            ["RESET SETTINGS"] = "설정 초기화",
            ["Resets all settings to default. Are you sure ?"] = "모든 설정이 기본값으로 초기화됩니다. 계속하시겠습니까?",
            ["Yes"] = "예",
            ["No"] = "아니오",
            ["Listening…"] = "입력 대기 중…",
            ["modifier, key or side mouse button (Mouse 4 / 5)"] = "보조 키, 일반 키 또는 마우스 측면 버튼(Mouse 4 / 5)",
            ["key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt)"] = "키, 마우스 측면 버튼(Mouse 4 / 5) 또는 조합 키(Ctrl / Shift / Alt)",
            // Segments / options
            ["Default"] = "기본값",
            ["Quick-cast"] = "빠른 시전",
            ["Click to confirm"] = "클릭하여 확인",
            ["All units"] = "모든 유닛",
            ["Closest unit (to the target)"] = "가장 가까운 유닛 (대상 기준)",
            ["One unit per press (in turn)"] = "누를 때마다 한 유닛씩 (순서대로)",
            ["Game default"] = "게임 기본값",
            ["Closest unit"] = "가장 가까운 유닛",
            ["All"] = "모두",
            // Units tab
            ["The game's unit data isn't loaded yet."] = "게임의 유닛 데이터가 아직 로드되지 않았습니다.",
            ["UNITS"] = "유닛",
            ["BUILDINGS"] = "건물",
            ["   BUILDINGS"] = "   건물",
            ["Pick a unit or a building in the list (or select one in game) to edit its card."] = "목록에서 유닛이나 건물을 선택하거나 게임 내에서 선택해 카드를 편집하세요.",
            ["Building"] = "건물",
            ["Click a button of the card."] = "카드의 버튼을 클릭하세요.",
            ["Keys on this card"] = "이 카드의 단축키",
            ["ACTION"] = "동작",
            ["every unit"] = "모든 유닛",
            ["every building"] = "모든 건물",
            ["This unit has no wargear."] = "이 유닛에는 워기어가 없습니다.",
            ["WARGEAR PLAN"] = "워기어 계획",
            ["UPGRADE PLAN"] = "업그레이드 계획",
            ["Planned"] = "계획됨",
            ["Installed"] = "장착됨",
            ["no slot"] = "슬롯 없음",
            ["unbound: set it in the Global tab"] = "미지정: 전역 탭에서 설정하세요",
            ["Plan 1 · 2 · 3"] = "계획 1 · 2 · 3",
            ["Clear plan"] = "계획 초기화",
            ["M1 plans - M2 removes - buy key unbound (Global tab)"] = "좌클릭 계획 - 우클릭 제거 - 구매 키 미지정 (전역 탭)",
            ["Research to buildings"] = "건물 연구",
            ["Upgrades"] = "업그레이드",
            ["Empty"] = "비어 있음",
            ["Structure"] = "구조물",
            ["The game data has no build menu for this faction. Its keys are the same as every faction's:"] = "게임 데이터에 이 진영의 건설 메뉴가 없습니다. 단축키는 모든 진영과 동일합니다:",
            ["Click a slot of the build menu."] = "건설 메뉴의 슬롯을 클릭하세요.",
            ["No ability"] = "능력 없음",
            ["No slot offers it: the plan's key skips it."] = "제공하는 슬롯이 없어 계획 단축키가 이를 건너뜁니다.",
            ["Ability"] = "능력",
            ["Hide"] = "숨기기",
            ["Show"] = "표시",
            ["Go to ›"] = "이동 ›",
            ["no key"] = "키 없음",
            ["now"] = "현재:",
            ["quick-cast"] = "빠른 시전",
            ["click to confirm"] = "클릭하여 확인",
            // Inspector
            ["Hotkeys"] = "단축키",
            ["Cast mode"] = "시전 방식",
            ["Auto-cast at spawn"] = "생성 시 자동 시전",
            ["Ability multicast"] = "능력 다중 시전",
            ["Passive ability · no key"] = "지속 능력 · 키 없음",
            ["Weapon · no key"] = "무기 · 키 없음",
            ["Reset to the game's key"] = "게임 기본 키로 초기화",
            ["Reset to the slot's key"] = "슬롯 키로 초기화",
            ["Reset to the place's key"] = "위치 키로 초기화",
            ["Reset to the menu's key"] = "메뉴 키로 초기화",
            ["Upgrade place · every building"] = "업그레이드 위치 · 모든 건물",
            ["Upgrade place · the game has no key"] = "업그레이드 위치 · 게임 기본 키 없음",
            ["Wargear menu · every unit"] = "워기어 메뉴 · 모든 유닛",
            ["Wargear menu · the game has no key"] = "워기어 메뉴 · 게임 기본 키 없음",
            ["Mod hotkey · every unit"] = "모드 단축키 · 모든 유닛",
            ["This unit only"] = "이 유닛 전용",
            ["Game command · every unit"] = "게임 명령 · 모든 유닛",
            ["The game has no key for it"] = "게임에 지정된 키가 없습니다",
            // Global tab
            ["Default unit card"] = "기본 유닛 카드",
            ["Game hotkeys"] = "게임 단축키",
            ["Fair"] = "공정 모드",
            ["Disable"] = "비활성화",
            // Hover tooltips
            ["Keep only custom key rebinds; turns off all automation, quick-cast, multicast, mod hotkeys, and the buildings bar. Defaults on in multiplayer."] = "사용자 지정 단축키만 유지하고 모든 자동화, 즉시 시전, 다중 시전, 모드 단축키 및 건물 표시줄을 끕니다. 멀티플레이어에서는 기본적으로 켜집니다.",
            ["Reset all Better Hotkeys settings, overrides, plans, and game key rebinds back to defaults."] = "모든 Better Hotkeys 설정, 재정의, 계획 및 게임 단축키를 기본값으로 초기화합니다.",
            ["Turn the mod completely off so the base game handles all hotkeys. Your saved settings are kept."] = "모드를 완전히 꺼서 기본 게임이 모든 단축키를 처리하도록 합니다. 저장된 설정은 유지됩니다.",
            ["Selects the idle builder closest to your cursor (or all idle builders, depending on the default below). Double-tap centers the camera."] = "커서에서 가장 가까운 유휴 건설자를 선택합니다(아래 설정에 따라 모두 선택). 두 번 누르면 카메라가 이동합니다.",
            ["Selects all combat units, leaving repair-capable builders out."] = "수리 가능한 건설자를 제외한 모든 전투 유닛을 선택합니다.",
            ["Deploys the first available squad from your reserve."] = "예비군에서 첫 번째로 배치 가능한 분대를 배치합니다.",
            ["Buys all affordable planned upgrades and research in Plan 1 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "선택한 분대 또는 건물의 계획 1에 있는 구매 가능한 모든 업그레이드와 연구를 순서대로 구매하며, 자원이 부족하면 멈춥니다.",
            ["Buys all affordable planned upgrades and research in Plan 2 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "선택한 분대 또는 건물의 계획 2에 있는 구매 가능한 모든 업그레이드와 연구를 순서대로 구매하며, 자원이 부족하면 멈춥니다.",
            ["Buys all affordable planned upgrades and research in Plan 3 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "선택한 분대 또는 건물의 계획 3에 있는 구매 가능한 모든 업그레이드와 연구를 순서대로 구매하며, 자원이 부족하면 멈춥니다.",
            ["Switches the selected squads directly to Aggressive stance without cycling."] = "선택한 분대를 순환 없이 바로 공격 태세로 전환합니다.",
            ["Switches the selected squads directly to Defensive stance without cycling."] = "선택한 분대를 순환 없이 바로 방어 태세로 전환합니다.",
            ["Switches the selected squads directly to Hold Position stance without cycling."] = "선택한 분대를 순환 없이 바로 위치 사수 태세로 전환합니다.",
            ["Hold this modifier and press an ability's key to toggle its auto-cast on or off for all selected squads."] = "이 보조 키를 누른 채 능력 키를 누르면 선택한 모든 분대의 자동 시전을 켜거나 끕니다.",
            ["Hold this modifier and press a control group key to remove the selected units from that group."] = "이 보조 키를 누른 채 부대 지정 키를 누르면 선택한 유닛을 해당 부대에서 제거합니다.",
            ["Hold this modifier and press a control group key to automatically add future squads of the selected unit types to that group."] = "이 보조 키를 누른 채 부대 지정 키를 누르면 앞으로 생산되는 같은 유닛 유형이 자동으로 해당 부대에 추가됩니다.",
            ["Layout used to display key names on badges and in the editor (Auto reads your OS keyboard layout)."] = "배지와 편집기에 키 이름을 표시할 키보드 배열입니다(자동은 OS 배열 사용).",
            ["Automatically turns Reinforce auto-cast on for newly spawned squads."] = "새로 생성된 분대의 충원 자동 시전을 자동으로 켭니다.",
            ["Targeted abilities cast immediately at the cursor on keypress, without needing a left click."] = "대상 지정 능력을 키를 누르는 즉시 클릭 없이 커서 위치에 시전합니다.",
            ["Attack-move orders immediately at the cursor on keypress, without needing a left click."] = "공격 이동 명령을 키를 누르는 즉시 클릭 없이 커서 위치에 내립니다.",
            ["Controls whether casting an ability with multiple squads selected uses only the closest squad or lets the game cast with all."] = "여러 분대가 선택된 상태에서 능력을 시전할 때 가장 가까운 분대만 사용할지 게임 기본 동작을 따를지 설정합니다.",
            ["All, spread orders: building hotkeys select every matching building and spread production/orders across them. One at a time: cycles one building per press."] = "모두(명령 분산): 건물 단축키로 같은 건물을 모두 선택하고 생산 명령을 분산합니다. 하나씩: 누를 때마다 한 건물씩 순환합니다.",
            ["Shows a quick-access bar of your buildings on the HUD."] = "HUD에 건물 빠른 선택 표시줄을 표시합니다.",
            ["One per unit: adding a unit to a group removes it from others. Several per unit: a unit can belong to multiple control groups."] = "유닛당 하나: 부대에 추가하면 다른 부대에서 제외됩니다. 유닛당 여러 개: 한 유닛이 여러 부대에 속할 수 있습니다.",
            ["Deploys reserve squads directly at the cursor position instead of waiting for a click."] = "클릭을 기다리지 않고 커서 위치에 예비군 분대를 즉시 배치합니다.",
            ["When box-selecting both combat units and repair-capable builders, keeps only the combat units selected."] = "전투 유닛과 수리 가능한 건설자를 함께 드래그 선택할 때 전투 유닛만 남깁니다.",
            ["Choose whether the idle builder hotkey selects one builder per press (closest to cursor first) or all idle builders at once."] = "유휴 건설자 단축키가 누를 때마다 한 명씩(커서와 가장 가까운 순) 선택할지 모두 선택할지 정합니다.",
            ["Repair-capable only excludes combat squads that can also construct (such as Ork Boyz); all builders includes them."] = "수리 가능만 선택하면 건설 가능한 전투 분대(오크 보이즈 등)를 제외하고, 모든 건설자는 포함합니다.",
            ["Writes extra diagnostic lines to BepInEx/LogOutput.log for troubleshooting."] = "문제 해결을 위해 BepInEx/LogOutput.log에 추가 진단 로그를 기록합니다.",
            ["Normal waits for a click to confirm targeted abilities; Quick casts immediately at the cursor on keypress."] = "일반은 대상 지정 능력에 클릭 확인을 기다리고, 즉시 시전은 키를 누르면 커서 위치에 바로 시전합니다.",
            ["Automatically turns auto-cast on for this ability when the squad spawns."] = "분대가 생성될 때 이 능력의 자동 시전을 자동으로 켭니다.",
            ["When multiple squads are selected: Off uses default game behavior, Closest casts with the squad nearest the cursor, All casts with every selected squad."] = "여러 분대 선택 시: 끄기는 게임 기본 동작, 가장 가까움은 커서에 가장 가까운 분대만 시전, 모두는 선택한 모든 분대가 시전합니다.",
            ["Upgrade and research plan bought in order (as far as resources allow) when you press the matching Buy upgrade plan hotkey."] = "해당 업그레이드 계획 구매 단축키를 누르면 자원이 허용하는 범위에서 순서대로 구매되는 업그레이드 및 연구 목록입니다.",
            ["Removes all items from this unit's current upgrade plan."] = "이 유닛의 현재 업그레이드 계획에서 모든 항목을 제거합니다.",
            ["Reset to game's hotkeys"] = "게임 단축키로 초기화",
            ["The game's keys aren't loaded yet (they are once a battle has started)."] = "게임 단축키가 아직 로드되지 않았습니다 (전투 시작 후 로드됩니다).",
            ["Game key"] = "게임 키",
            ["Mod hotkeys"] = "모드 단축키",
            ["Open this editor"] = "이 편집기 열기",
            ["Select closest idle builder"] = "가장 가까운 유휴 건설자 선택",
            ["Select all army"] = "모든 병력 선택",
            ["Deploy first reserve"] = "첫 번째 예비군 배치",
            ["Buy upgrade plan"] = "업그레이드 계획 구매",
            ["Buy upgrade plan 2"] = "업그레이드 계획 2 구매",
            ["Buy upgrade plan 3"] = "업그레이드 계획 3 구매",
            ["Hold position"] = "위치 사수",
            ["Mod modifiers"] = "모드 보조 키",
            ["Auto-cast toggle"] = "자동 시전 전환",
            ["Remove from control group"] = "제어 그룹에서 제거",
            ["Control group modifiers"] = "제어 그룹 보조 키",
            ["Create group"] = "그룹 생성",
            ["Add to group"] = "그룹에 추가",
            ["Select Structure"] = "구조물 선택",
            ["HQ"] = "본부",
            ["Auto-add unit type to control group"] = "유닛 유형 제어 그룹 자동 추가",
            ["Buildings"] = "건물",
            ["Defaults"] = "기본 설정",
            ["Melee / ranged (every unit)"] = "근접 / 원거리 (모든 유닛)",
            ["Attach to hero (every unit)"] = "영웅에 합류 (모든 유닛)",
            ["Auto-cast reinforcement at spawn"] = "생성 시 충원 자동 시전",
            ["Quick-cast by default"] = "기본 빠른 시전",
            ["Quick-cast attack-move"] = "빠른 공격 이동",
            ["Building keys select"] = "건물 키 선택 방식",
            ["One at a time"] = "한 번에 하나씩",
            ["All, spread orders"] = "모두 선택, 명령 분산",
            ["Buildings bar"] = "건물 표시줄",
            ["selected"] = "선택됨",
            ["Revert to game key"] = "게임 키로 되돌리기",
            ["Several per unit"] = "유닛당 여러 개",
            ["One per unit"] = "유닛당 하나",
            ["Deploy reserve at the cursor"] = "커서 위치에 예비군 배치",
            ["Box select leaves builders out"] = "드래그 선택 시 건설자 제외",
            ["Idle builder hotkey"] = "유휴 건설자 단축키",
            ["all idle builders"] = "모든 유휴 건설자",
            ["one per press"] = "누를 때마다 하나씩",
            ["Idle builders selected"] = "선택할 유휴 건설자",
            ["Detailed log"] = "상세 로그",
            ["all builders"] = "모든 건설자",
            ["repair-capable only"] = "수리 가능 유닛만",
            // Key capture
            ["Press the modifier, key or side mouse button (Mouse 4 / 5) now."] = "보조 키, 일반 키 또는 마우스 측면 버튼(Mouse 4 / 5)을 누르세요.",
            ["Press the key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt) now."] = "키, 마우스 측면 버튼(Mouse 4 / 5) 또는 조합 키(Ctrl / Shift / Alt)를 누르세요.",
            // Stats / tooltip section labels
            ["Weapons (per squad, before armor)"] = "무기 (분대당, 장갑 적용 전)",
            ["Wargear weapons (per model)"] = "워기어 무기 (모델당)",
            ["Hidden modifiers"] = "숨겨진 보정치",
            ["Upkeep: "] = "유지비: ",
            ["Damage per minute"] = "분당 피해량",
            ["Upgrade effects"] = "업그레이드 효과",
            ["System data"] = "시스템 데이터",
            ["Simulation data"] = "시뮬레이션 데이터",
            ["Shared simulation data"] = "공유 시뮬레이션 데이터",
            ["Weapon simulation data dict"] = "무기 시뮬레이션 데이터",
            ["Veterancy simulation data"] = "숙련도 시뮬레이션 데이터",
            ["Charge refill cooldown"] = "충전 대기시간",
            ["Max health"] = "최대 체력",
            ["Needs: "] = "필요: ",
            ["all targets"] = "모든 대상",
            ["per hit"] = "적중당",
            ["only while moving"] = "이동 중에만",
            ["on hit: "] = "적중 시: ",
        },
        Fragments = SortFragments(new[]
        {
            ("): only one of each works", "): 각 그룹당 하나만 작동"),
            ("key conflicts", "키 충돌"),
            ("several keys (change them in the game's Controls menu)", "여러 키 (게임의 조작 메뉴에서 변경)"),
            ("Key conflicts (", "키 충돌 ("),
            ("KEY CONFLICT", "키 충돌"),
            ("both fire while a unit is selected", "유닛 선택 시 둘 다 실행됨"),
            ("the game's key is off while it is set", "설정 시 게임 키 비활성화"),
            ("both fire", "둘 다 실행됨"),
            ("all fire", "모두 실행됨"),
            ("Game data · ", "게임 데이터 · "),
            ("Skills & upgrades · ", "능력 및 업그레이드 · "),
            ("Orders · ", "명령 · "),
            (" only", " 전용"),
            ("Tooltip · ", "툴팁 · "),
            ("<b>CONFLICT</b>", "<b>충돌</b>"),
            (" conflicts</color>", "개 충돌</color>"),
            (" conflict</color>", "개 충돌</color>"),
            (" changed</color>", "개 변경됨</color>"),
            (" set</color>", "개 설정됨</color>"),
            (" · every building", " · 모든 건물"),
            (" · every build menu", " · 모든 건설 메뉴"),
            (" · every unit", " · 모든 유닛"),
            (" · every faction", " · 모든 진영"),
            (" · the game has no key", " · 게임 기본 키 없음"),
            (" · passive", " · 지속"),
            (" (every unit's card)", " (모든 유닛 카드)"),
            (" (every unit)", " (모든 유닛)"),
            (" build menu only)", " 건설 메뉴 전용)"),
            (" only)", " 전용)"),
            (" (auto)", " (자동)"),
            ("Key for building ", "건물 키: "),
            ("Add key for ", "키 추가: "),
            ("Key for ", "키: "),
            ("Plan ", "계획 "),
            ("Press the ", ""),
            (" now.", "을(를) 누르세요."),
            ("modifier, key or side mouse button (Mouse 4 / 5)", "보조 키, 일반 키 또는 마우스 측면 버튼(Mouse 4 / 5)"),
            ("key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt)", "키, 마우스 측면 버튼(Mouse 4 / 5) 또는 조합 키(Ctrl / Shift / Alt)"),
            ("Order slot ", "명령 슬롯 "),
            ("Research slot ", "연구 슬롯 "),
            ("Production slot ", "생산 슬롯 "),
            ("Build menu slot ", "건설 메뉴 슬롯 "),
            ("Upgrade place", "업그레이드 위치"),
            ("Card slot", "카드 슬롯"),
            ("Slot ", "슬롯 "),
        }),
    };

    // The mod's own texts in French, worded with the game's own vocabulary (équipement de guerre wargear,
    // capacité ability, attaché attach, posture stance, groupe de contrôle control group, structure). A text the game has is in GameTerms.
    private static readonly Locale FrLocale = new()
    {
        Patterns = new[]
        {
            (new Regex(@"^(\d+) set$"), "$1 défini(s)"),
            (new Regex(@"^(\d+) changed$"), "$1 modifié(s)"),
            (new Regex(@"^Ability (\d+)$"), "Capacité $1"),
            (new Regex(@"^Attached (\d+)$"), "Attaché $1"),
            (new Regex(@"^Plan (\d+)$"), "Plan $1"),
            (new Regex(@"^(.+) only$"), "$1 uniquement"),
            (new Regex(@"^M1 plans - M2 removes - (.+) buys$"), "Clic G planifie - Clic D retire - $1 achète"),
        },
        Exact = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // Window
            ["Global"] = "Général",
            ["GLOBAL"] = "GÉNÉRAL",
            ["Close (Esc)"] = "Fermer (Échap)",
            ["REBIND KEY"] = "RÉAFFECTER LA TOUCHE",
            ["RESET SETTINGS"] = "RÉINITIALISER LES PARAMÈTRES",
            ["Resets all settings to default. Are you sure ?"] = "Réinitialise tous les paramètres par défaut. Êtes-vous sûr ?",
            ["Yes"] = "Oui",
            ["No"] = "Non",
            ["Listening…"] = "En attente…",
            ["modifier, key or side mouse button (Mouse 4 / 5)"] = "modificateur, touche ou bouton latéral (Souris 4 / 5)",
            ["key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt)"] = "touche, bouton latéral (Souris 4 / 5) ou combinaison (Ctrl / Maj / Alt)",
            // Segments / options
            ["Default"] = "Par défaut",
            ["Quick-cast"] = "Lancement rapide",
            ["Click to confirm"] = "Cliquer pour confirmer",
            ["All units"] = "Toutes les unités",
            ["Closest unit (to the target)"] = "Unité la plus proche (de la cible)",
            ["One unit per press (in turn)"] = "Une unité par appui (à tour de rôle)",
            ["Game default"] = "Défaut du jeu",
            ["Closest unit"] = "Unité la plus proche",
            ["All"] = "Toutes",
            // Units tab
            ["The game's unit data isn't loaded yet."] = "Les données d'unités du jeu ne sont pas encore chargées.",
            ["UNITS"] = "UNITÉS",
            ["BUILDINGS"] = "BÂTIMENTS",
            ["   BUILDINGS"] = "   BÂTIMENTS",
            ["Pick a unit or a building in the list (or select one in game) to edit its card."] = "Choisissez une unité ou un bâtiment dans la liste (ou en jeu) pour modifier sa carte.",
            ["Building"] = "Bâtiment",
            ["Click a button of the card."] = "Cliquez sur un bouton de la carte.",
            ["Keys on this card"] = "Touches de cette carte",
            ["ACTION"] = "ACTION",
            ["every unit"] = "toutes les unités",
            ["every building"] = "tous les bâtiments",
            ["This unit has no wargear."] = "Cette unité n'a pas d'équipement de guerre.",
            ["WARGEAR PLAN"] = "ÉQUIPEMENT",
            ["UPGRADE PLAN"] = "AMÉLIORATIONS",
            ["Planned"] = "Planifié",
            ["Installed"] = "Installé",
            ["no slot"] = "aucun emplacement",
            ["unbound: set it in the Global tab"] = "non assignée : à définir dans l'onglet Général",
            ["Plan 1 · 2 · 3"] = "Plan 1 · 2 · 3",
            ["Clear plan"] = "Effacer le plan",
            ["M1 plans - M2 removes - buy key unbound (Global tab)"] = "Clic G planifie - Clic D retire - touche d'achat non assignée (onglet Général)",
            ["Research to buildings"] = "Recherches des bâtiments",
            ["Upgrades"] = "Améliorations",
            ["Empty"] = "Vide",
            ["Structure"] = "Bâtiment",
            ["The game data has no build menu for this faction. Its keys are the same as every faction's:"] = "Les données du jeu n'ont pas de menu de construction pour cette faction. Ses touches sont identiques aux autres :",
            ["Click a slot of the build menu."] = "Cliquez sur un emplacement du menu de construction.",
            ["No ability"] = "Aucune capacité",
            ["No slot offers it: the plan's key skips it."] = "Aucun emplacement ne la propose : la touche du plan l'ignore.",
            ["Ability"] = "Capacité",
            ["Hide"] = "Masquer",
            ["Show"] = "Afficher",
            ["Go to ›"] = "Aller ›",
            ["no key"] = "aucune touche",
            ["now"] = "actuel :",
            ["quick-cast"] = "lancement rapide",
            ["click to confirm"] = "cliquer pour confirmer",
            // Inspector
            ["Hotkeys"] = "Raccourcis",
            ["Cast mode"] = "Mode de lancement",
            ["Auto-cast at spawn"] = "Auto à l'apparition",
            ["Ability multicast"] = "Lancement multiple",
            ["Passive ability · no key"] = "Capacité passive · aucune touche",
            ["Weapon · no key"] = "Arme · aucune touche",
            ["Reset to the game's key"] = "Réinitialiser (touche du jeu)",
            ["Reset to the slot's key"] = "Réinitialiser (touche d'emplacement)",
            ["Reset to the place's key"] = "Réinitialiser (touche de position)",
            ["Reset to the menu's key"] = "Réinitialiser (touche du menu)",
            ["Upgrade place · every building"] = "Emplacement d'amélioration · tous les bâtiments",
            ["Upgrade place · the game has no key"] = "Emplacement d'amélioration · aucune touche du jeu",
            ["Wargear menu · every unit"] = "Menu d'équipement de guerre · toutes les unités",
            ["Wargear menu · the game has no key"] = "Menu d'équipement de guerre · aucune touche du jeu",
            ["Mod hotkey · every unit"] = "Raccourci du mod · toutes les unités",
            ["This unit only"] = "Cette unité uniquement",
            ["Game command · every unit"] = "Ordre du jeu · toutes les unités",
            ["The game has no key for it"] = "Le jeu n'a pas de touche pour ceci",
            // Global tab
            ["Default unit card"] = "Carte d'unité par défaut",
            ["Game hotkeys"] = "Raccourcis du jeu",
            ["Fair"] = "Équitable",
            ["Disable"] = "Désactiver",
            // Hover tooltips
            ["Keep only custom key rebinds; turns off all automation, quick-cast, multicast, mod hotkeys, and the buildings bar. Defaults on in multiplayer."] = "Ne garde que les touches personnalisées ; désactive l'automatisation, le lancement rapide, le multicast, les raccourcis du mod et la barre des bâtiments. Activé par défaut en multijoueur.",
            ["Reset all Better Hotkeys settings, overrides, plans, and game key rebinds back to defaults."] = "Réinitialise tous les paramètres, touches personnalisées, plans et raccourcis du jeu aux valeurs par défaut.",
            ["Turn the mod completely off so the base game handles all hotkeys. Your saved settings are kept."] = "Désactive complètement le mod pour laisser le jeu gérer tous les raccourcis. Vos paramètres enregistrés sont conservés.",
            ["Selects the idle builder closest to your cursor (or all idle builders, depending on the default below). Double-tap centers the camera."] = "Sélectionne le bâtisseur inactif le plus proche du curseur (ou tous selon l'option ci-dessous). Double-appui centre la caméra.",
            ["Selects all combat units, leaving repair-capable builders out."] = "Sélectionne toutes les unités de combat, en excluant les bâtisseurs capables de réparer.",
            ["Deploys the first available squad from your reserve."] = "Déploie la première escouade disponible de votre réserve.",
            ["Buys all affordable planned upgrades and research in Plan 1 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "Achète dans l'ordre toutes les améliorations et recherches abordables du Plan 1 pour les escouades ou bâtiments sélectionnés, jusqu'à épuisement des ressources.",
            ["Buys all affordable planned upgrades and research in Plan 2 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "Achète dans l'ordre toutes les améliorations et recherches abordables du Plan 2 pour les escouades ou bâtiments sélectionnés, jusqu'à épuisement des ressources.",
            ["Buys all affordable planned upgrades and research in Plan 3 for the selected squad(s) or building(s), in order, stopping when resources run out."] = "Achète dans l'ordre toutes les améliorations et recherches abordables du Plan 3 pour les escouades ou bâtiments sélectionnés, jusqu'à épuisement des ressources.",
            ["Switches the selected squads directly to Aggressive stance without cycling."] = "Passe directement les escouades sélectionnées en posture Agressive sans faire défiler.",
            ["Switches the selected squads directly to Defensive stance without cycling."] = "Passe directement les escouades sélectionnées en posture Défensive sans faire défiler.",
            ["Switches the selected squads directly to Hold Position stance without cycling."] = "Passe directement les escouades sélectionnées en posture Tenir la position sans faire défiler.",
            ["Hold this modifier and press an ability's key to toggle its auto-cast on or off for all selected squads."] = "Maintenez cette touche et appuyez sur une compétence pour activer/désactiver son lancement auto sur toutes les escouades sélectionnées.",
            ["Hold this modifier and press a control group key to remove the selected units from that group."] = "Maintenez cette touche et appuyez sur un groupe de contrôle pour en retirer les unités sélectionnées.",
            ["Hold this modifier and press a control group key to automatically add future squads of the selected unit types to that group."] = "Maintenez cette touche et appuyez sur un groupe de contrôle pour y ajouter automatiquement les futures escouades des types sélectionnés.",
            ["Layout used to display key names on badges and in the editor (Auto reads your OS keyboard layout)."] = "Disposition utilisée pour afficher le nom des touches sur les badges et dans l'éditeur (Auto lit votre disposition système).",
            ["Automatically turns Reinforce auto-cast on for newly spawned squads."] = "Active automatiquement le renfort automatique pour les nouvelles escouades.",
            ["Targeted abilities cast immediately at the cursor on keypress, without needing a left click."] = "Les compétences ciblées se lancent immédiatement sous le curseur à l'appui, sans clic gauche.",
            ["Attack-move orders immediately at the cursor on keypress, without needing a left click."] = "L'ordre Attaquer-déplacer se lance immédiatement sous le curseur à l'appui, sans clic gauche.",
            ["Controls whether casting an ability with multiple squads selected uses only the closest squad or lets the game cast with all."] = "Détermine si une compétence lancée avec plusieurs escouades n'utilise que la plus proche du curseur ou laisse le jeu tout lancer.",
            ["All, spread orders: building hotkeys select every matching building and spread production/orders across them. One at a time: cycles one building per press."] = "Tous (répartir) : sélectionne tous les bâtiments de ce type et répartit la production. Un à la fois : parcourt un bâtiment par appui.",
            ["Shows a quick-access bar of your buildings on the HUD."] = "Affiche une barre d'accès rapide à vos bâtiments sur le HUD.",
            ["One per unit: adding a unit to a group removes it from others. Several per unit: a unit can belong to multiple control groups."] = "Un par unité : ajouter à un groupe retire des autres. Plusieurs par unité : une unité peut appartenir à plusieurs groupes.",
            ["Deploys reserve squads directly at the cursor position instead of waiting for a click."] = "Déploie les escouades de réserve directement sous le curseur sans attendre un clic.",
            ["When box-selecting both combat units and repair-capable builders, keeps only the combat units selected."] = "Lors d'une sélection au rectangle contenant des unités de combat et des bâtisseurs réparateurs, ne garde que les unités de combat.",
            ["Choose whether the idle builder hotkey selects one builder per press (closest to cursor first) or all idle builders at once."] = "Choisit si le raccourci sélectionne un bâtisseur inactif par appui (le plus proche d'abord) ou tous d'un coup.",
            ["Repair-capable only excludes combat squads that can also construct (such as Ork Boyz); all builders includes them."] = "Réparateurs uniquement exclut les escouades de combat pouvant construire (ex. Boyz Orks) ; tous les bâtisseurs les inclut.",
            ["Writes extra diagnostic lines to BepInEx/LogOutput.log for troubleshooting."] = "Écrit des détails supplémentaires dans BepInEx/LogOutput.log pour le diagnostic.",
            ["Normal waits for a click to confirm targeted abilities; Quick casts immediately at the cursor on keypress."] = "Normal attend un clic pour confirmer les compétences ciblées ; Rapide lance immédiatement sous le curseur.",
            ["Automatically turns auto-cast on for this ability when the squad spawns."] = "Active automatiquement le lancement auto de cette compétence à l'apparition de l'escouade.",
            ["When multiple squads are selected: Off uses default game behavior, Closest casts with the squad nearest the cursor, All casts with every selected squad."] = "Avec plusieurs escouades : Désactivé utilise le jeu par défaut, Plus proche lance avec l'escouade la plus proche du curseur, Toutes lance avec chaque escouade.",
            ["Upgrade and research plan bought in order (as far as resources allow) when you press the matching Buy upgrade plan hotkey."] = "Plan d'améliorations et de recherches acheté dans l'ordre (selon vos ressources) avec le raccourci Acheter plan d'amélioration correspondant.",
            ["Removes all items from this unit's current upgrade plan."] = "Supprime tous les éléments du plan d'amélioration actuel de cette unité.",
            ["Reset to game's hotkeys"] = "Réinitialiser aux touches du jeu",
            ["The game's keys aren't loaded yet (they are once a battle has started)."] = "Les touches du jeu ne sont pas encore chargées (elles le sont une fois la bataille lancée).",
            ["Game key"] = "Touche du jeu",
            ["Mod hotkeys"] = "Raccourcis du mod",
            ["Open this editor"] = "Ouvrir cet éditeur",
            ["Select closest idle builder"] = "Bâtisseur inactif le plus proche",
            ["Select all army"] = "Sélectionner toute l'armée",
            ["Deploy first reserve"] = "Déployer la 1re réserve",
            ["Buy upgrade plan"] = "Acheter plan d'amélioration",
            ["Buy upgrade plan 2"] = "Acheter plan d'amélioration 2",
            ["Buy upgrade plan 3"] = "Acheter plan d'amélioration 3",
            ["Hold position"] = "Tenir la position",
            ["Mod modifiers"] = "Modificateurs du mod",
            ["Auto-cast toggle"] = "Basculer le lancement auto",
            ["Remove from control group"] = "Retirer du groupe de contrôle",
            ["Control group modifiers"] = "Modificateurs de groupe",
            ["Create group"] = "Créer un groupe",
            ["Add to group"] = "Ajouter au groupe",
            ["Select Structure"] = "Sélectionner une structure",
            ["HQ"] = "QG",
            ["Auto-add unit type to control group"] = "Ajout auto du type au groupe",
            ["Buildings"] = "Bâtiments",
            ["Defaults"] = "Paramètres par défaut",
            ["Melee / ranged (every unit)"] = "Mêlée / distance (toutes unités)",
            ["Attach to hero (every unit)"] = "Attacher au héros (toutes unités)",
            ["Auto-cast reinforcement at spawn"] = "Renfort auto à l'apparition",
            ["Quick-cast by default"] = "Lancement rapide par défaut",
            ["Quick-cast attack-move"] = "Attaque-mouvement rapide",
            ["Building keys select"] = "Touches de bâtiments",
            ["One at a time"] = "Un à la fois",
            ["All, spread orders"] = "Tous, répartir les ordres",
            ["Buildings bar"] = "Barre des bâtiments",
            ["selected"] = "sélectionné",
            ["Revert to game key"] = "Revenir à la touche du jeu",
            ["Several per unit"] = "Plusieurs par unité",
            ["One per unit"] = "Un par unité",
            ["Deploy reserve at the cursor"] = "Déployer la réserve au curseur",
            ["Box select leaves builders out"] = "Sélection cadre sans bâtisseurs",
            ["Idle builder hotkey"] = "Touche bâtisseur inactif",
            ["all idle builders"] = "tous les inactifs",
            ["one per press"] = "un par appui",
            ["Idle builders selected"] = "Bâtisseurs inactifs visés",
            ["Detailed log"] = "Journal détaillé",
            ["all builders"] = "tous les bâtisseurs",
            ["repair-capable only"] = "réparateurs uniquement",
            // Key capture
            ["Press the modifier, key or side mouse button (Mouse 4 / 5) now."] = "Appuyez sur un modificateur, une touche ou un bouton latéral (Souris 4 / 5).",
            ["Press the key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt) now."] = "Appuyez sur une touche, un bouton latéral (Souris 4 / 5) ou une combinaison (Ctrl / Maj / Alt).",
            // Stats / tooltip section labels
            ["Weapons (per squad, before armor)"] = "Armes (par escouade, avant armure)",
            ["Wargear weapons (per model)"] = "Armes d'équipement de guerre (par figurine)",
            ["Hidden modifiers"] = "Modificateurs cachés",
            ["Upkeep: "] = "Entretien : ",
            ["Damage per minute"] = "Dégâts par minute",
            ["Upgrade effects"] = "Effets de l'amélioration",
            ["System data"] = "Données système",
            ["Simulation data"] = "Données de simulation",
            ["Shared simulation data"] = "Données de simulation partagées",
            ["Weapon simulation data dict"] = "Données de simulation d'arme",
            ["Veterancy simulation data"] = "Données de vétérance",
            ["Charge refill cooldown"] = "Recharge des charges",
            ["Max health"] = "Santé max",
            ["Needs: "] = "Requiert : ",
            ["all targets"] = "toutes les cibles",
            ["per hit"] = "par coup",
            ["only while moving"] = "en mouvement uniquement",
            ["on hit: "] = "à l'impact : ",
        },
        Fragments = SortFragments(new[]
        {
            ("): only one of each works", ") : un seul par groupe fonctionne"),
            ("key conflicts", "conflits de touches"),
            ("several keys (change them in the game's Controls menu)", "plusieurs touches (à modifier dans les Contrôles du jeu)"),
            ("Key conflicts (", "Conflits de touches ("),
            ("KEY CONFLICT", "CONFLIT DE TOUCHE"),
            ("both fire while a unit is selected", "les deux s'activent avec une unité sélectionnée"),
            ("the game's key is off while it is set", "la touche du jeu est désactivée tant que défini"),
            ("both fire", "les deux s'activent"),
            ("all fire", "toutes s'activent"),
            ("Game data · ", "Données du jeu · "),
            ("Skills & upgrades · ", "Compétences et améliorations · "),
            ("Orders · ", "Ordres · "),
            (" only", " uniquement"),
            ("Tooltip · ", "Infobulle · "),
            ("<b>CONFLICT</b>", "<b>CONFLIT</b>"),
            (" conflicts</color>", " conflits</color>"),
            (" conflict</color>", " conflit</color>"),
            (" changed</color>", " modifié(s)</color>"),
            (" set</color>", " défini(s)</color>"),
            (" · every building", " · tous les bâtiments"),
            (" · every build menu", " · tous les menus de construction"),
            (" · every unit", " · toutes les unités"),
            (" · every faction", " · toutes les factions"),
            (" · the game has no key", " · aucune touche du jeu"),
            (" · passive", " · passif"),
            (" (every unit's card)", " (carte de toutes les unités)"),
            (" (every unit)", " (toutes les unités)"),
            (" build menu only)", " menu de construction uniquement)"),
            (" only)", " uniquement)"),
            (" (auto)", " (auto)"),
            ("Key for building ", "Touche pour le bâtiment "),
            ("Add key for ", "Ajouter une touche pour "),
            ("Key for ", "Touche pour "),
            ("Plan ", "Plan "),
            ("Press the ", "Appuyez sur "),
            (" now.", "."),
            ("modifier, key or side mouse button (Mouse 4 / 5)", "modificateur, touche ou bouton latéral (Souris 4 / 5)"),
            ("key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt)", "touche, bouton latéral (Souris 4 / 5) ou combinaison (Ctrl / Maj / Alt)"),
            ("Order slot ", "Emplacement d'ordre "),
            ("Research slot ", "Emplacement de recherche "),
            ("Production slot ", "Emplacement de production "),
            ("Build menu slot ", "Emplacement de construction "),
            ("Upgrade place", "Emplacement d'amélioration"),
            ("Card slot", "Emplacement de carte"),
            ("Slot ", "Emplacement "),
        }),
    };
}
