// The editor's texts in the game's text language (no setting of its own: it always follows the game).
// A text the game itself has (its Controls menu, HUD titles, buttons) comes from the game's localization (Loca),
// in whatever language the game shows; only the mod's own texts, which the game has no string for, are translated
// here, in Traditional Chinese. Unknown texts stay in English.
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

    /// <summary>The editor's text in the game's language: the game's own string when it has one, else (Chinese)
    /// the mod's translation, else as is. A label with a styled tail ("Close  &lt;color…&gt;(Esc)…") translates
    /// its head and keeps the tail.</summary>
    public static string T(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var cut = text.IndexOf("  <", StringComparison.Ordinal);
        if (cut > 0)
        {
            var head = text.Substring(0, cut).TrimEnd();
            var shown = Game(head) ?? (Chinese && Zh.TryGetValue(head, out var zhHead) ? zhHead : null);
            if (shown != null) return shown + (Chinese ? Fragmented(text.Substring(cut)) : text.Substring(cut));
        }
        if (Game(text) is { } game) return game;
        if (!Chinese) return text;
        if (Zh.TryGetValue(text, out var exact)) return exact;
        foreach (var (pattern, zh) in Patterns)
            if (pattern.IsMatch(text)) return pattern.Replace(text, zh);
        return Fragmented(text);
    }

    private static string Fragmented(string text)
    {
        foreach (var (en, zh) in Fragments)
            if (text.Contains(en, StringComparison.Ordinal)) text = text.Replace(en, zh, StringComparison.Ordinal);
        return text;
    }

    /// <summary>A label with a count or number: the whole text matched.</summary>
    private static readonly (Regex, string)[] Patterns =
    {
        (new Regex(@"^(\d+) set$"), "$1 項設定"),
        (new Regex(@"^(\d+) changed$"), "已更改 $1 項"),
        (new Regex(@"^Ability (\d+)$"), "能力 $1"),
        (new Regex(@"^Attached (\d+)$"), "附編 $1"),
        (new Regex(@"^Plan (\d+)$"), "計畫 $1"),
        (new Regex(@"^(.+) only$"), "$1 專屬"),
    };

    // The mod's own texts in Traditional Chinese, worded with the game's own vocabulary (戰甲 wargear, 能力 ability,
    // 附編 attach, 態勢 stance, 後備軍 reserve, 快速鍵 hotkey, 派系 faction). A text the game has is in GameTerms.
    private static readonly Dictionary<string, string> Zh = new(StringComparer.Ordinal)
    {
        // Window
        ["Global"] = "全域",
        ["GLOBAL"] = "全域",
        ["Close (Esc)"] = "關閉 (Esc)",
        ["REBIND KEY"] = "重新設定按鍵",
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
    };

    // Longest first: mixed labels (a count, a slot, a unit name) keep their own parts and get the mod's words.
    private static readonly (string en, string zh)[] Fragments = new[]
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
    }.OrderByDescending(f => f.Item1.Length).ToArray();
}
