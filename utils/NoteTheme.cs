using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using KimNotes.utils;

namespace KimNotes
{
    /// <summary>
    /// 便签主题：定义正文/文字/标题栏/图标等一整套配色，仿便笺的色板切换。
    /// </summary>
    public class NoteTheme
    {
        public int Id;
        public string Name;
        // Stable across display-name changes. Future themes need no server-side registration.
        internal string SyncKey;
        private int? LegacySlot;
        internal int WireId => LegacySlot ?? (Id <= 7 ? Id : Body.GetBrightness() < 0.5f ? 0 : 1);
        internal string WireVariant => WireId != 0 ? null : Body.GetBrightness() < 0.5f ? "night" : "green";
        internal static NoteTheme FromSyncKey(string key) =>
            string.IsNullOrEmpty(key) ? null : All.Find(t => t.SyncKey == key);

        // Old local files can store the original palette ID instead of its current equivalent.
        // A compatible fallback alone (e.g. ink-gray and night) does not make two themes equal.
        internal static int ResolveLegacyId(int id) => id switch
        {
            0 => 10,
            1 => 11,
            2 => 12,
            3 or 7 => 13,
            8 => 4,
            _ => id
        };

        public Color Body;        // 正文/工具栏底色
        public Color Text;        // 正文文字
        public Color Chrome;      // 标题栏底色
        public Color ChromeText;  // 标题栏文字
        public Color Icon;        // 工具栏图标默认色
        public Color IconHover;   // 工具栏图标悬停色
        public Color Divider;     // 工具栏顶部分隔线

        public static readonly List<NoteTheme> All = new List<NoteTheme>
        {
            new NoteTheme { Id = 0, Name = "浅蓝", Body = C(234,240,247), Text = C(43,47,54),
                Chrome = C(219,230,242), ChromeText = C(58,70,84), Icon = C(85,96,107), IconHover = C(74,127,193), Divider = C(205,216,228) },
            new NoteTheme { Id = 1, Name = "柠檬黄", Body = C(253,247,209), Text = C(63,58,42),
                Chrome = C(247,236,180), ChromeText = C(90,80,44), Icon = C(112,102,60), IconHover = C(176,144,40), Divider = C(226,214,160) },
            new NoteTheme { Id = 2, Name = "薄荷绿", Body = C(221,240,227), Text = C(40,54,46),
                Chrome = C(201,230,211), ChromeText = C(52,80,66), Icon = C(74,102,88), IconHover = C(46,140,102), Divider = C(186,214,198) },
            new NoteTheme { Id = 3, Name = "樱花粉", Body = C(251,227,238), Text = C(64,44,54),
                Chrome = C(245,207,224), ChromeText = C(104,60,82), Icon = C(122,89,104), IconHover = C(204,90,140), Divider = C(228,192,208) },
            new NoteTheme { Id = 4, SyncKey = "mountains", Name = "淡紫", Body = C(233,226,248), Text = C(48,44,64),
                Chrome = C(220,210,240), ChromeText = C(74,66,104), Icon = C(96,88,124), IconHover = C(122,90,200), Divider = C(206,196,232) },
            new NoteTheme { Id = 5, SyncKey = "sea-mist", Name = "天蓝", Body = C(217,236,251), Text = C(38,52,66),
                Chrome = C(196,224,246), ChromeText = C(44,74,102), Icon = C(70,100,124), IconHover = C(40,130,200), Divider = C(186,212,232) },
            new NoteTheme { Id = 6, SyncKey = "cloud-whale", Name = "纸白", Body = C(246,245,241), Text = C(43,47,54),
                Chrome = C(235,233,226), ChromeText = C(74,84,96), Icon = C(90,100,110), IconHover = C(74,127,193), Divider = C(214,224,236) },
            new NoteTheme { Id = 7, Name = "暖橙", Body = C(252,235,219), Text = C(90,70,54),
                Chrome = C(246,214,184), ChromeText = C(122,88,60), Icon = C(150,105,70), IconHover = C(214,120,50), Divider = C(236,201,171) },
            new NoteTheme { Id = 8, LegacySlot = 4, Name = "米白", Body = C(246,243,235), Text = C(45,39,34),
                Chrome = C(239,232,217), ChromeText = C(45,39,34), Icon = C(109,89,70), IconHover = C(119,92,68), Divider = C(231,222,208) },
            new NoteTheme { Id = 9, SyncKey = "night", LegacySlot = 0, Name = "暗夜", Body = C(27,36,53), Text = C(238,243,251),
                Chrome = C(36,48,70), ChromeText = C(238,243,251), Icon = C(154,173,204), IconHover = C(124,184,255), Divider = C(48,62,86) },
            new NoteTheme { Id = 10, SyncKey = "green", LegacySlot = 0, Name = "新绿", Body = C(237,245,234), Text = C(36,58,38),
                Chrome = C(222,237,218), ChromeText = C(52,77,54), Icon = C(89,114,87), IconHover = C(43,120,65), Divider = C(201,221,196) },
            new NoteTheme { Id = 11, SyncKey = "book", LegacySlot = 1, Name = "书页", Body = C(244,237,222), Text = C(62,54,36),
                Chrome = C(235,225,204), ChromeText = C(84,73,50), Icon = C(115,103,78), IconHover = C(143,93,32), Divider = C(219,207,183) },
            new NoteTheme { Id = 12, SyncKey = "blue", LegacySlot = 2, Name = "浅蓝", Body = C(236,243,250), Text = C(38,54,70),
                Chrome = C(223,235,247), ChromeText = C(56,74,92), Icon = C(94,111,128), IconHover = C(35,107,191), Divider = C(206,220,234) },
            new NoteTheme { Id = 13, SyncKey = "cherry", LegacySlot = 3, Name = "樱花", Body = C(250,240,244), Text = C(66,44,56),
                Chrome = C(245,227,235), ChromeText = C(89,61,76), Icon = C(128,93,108), IconHover = C(181,62,112), Divider = C(232,211,221) },
            new NoteTheme { Id = 14, SyncKey = "ink-gray", Name = "墨灰", Body = C(31,34,40), Text = C(230,234,240),
                Chrome = C(39,43,51), ChromeText = C(230,234,240), Icon = C(150,160,175), IconHover = C(114,180,255), Divider = C(50,56,68) },
            new NoteTheme { Id = 15, SyncKey = "plain-paper", Name = "素纸", Body = C(250,249,246), Text = C(41,40,36),
                Chrome = C(242,240,235), ChromeText = C(62,60,55), Icon = C(114,111,104), IconHover = C(46,107,230), Divider = C(228,225,218) },
        };

        private static Color C(int r, int g, int b) => Color.FromArgb(r, g, b);

        public static NoteTheme Current()
        {
            int id;
            int.TryParse(InitConfig.GetConfigValue("theme"), out id);
            return All.FirstOrDefault(t => t.Id == id) ?? All[0];
        }

        public static void Save(int id)
        {
            InitConfig.SetConfigValue("theme", id.ToString());
        }
    }
}
