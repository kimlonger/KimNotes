using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KimNotes.utils;
using KimNotes.Windows.Notes;
using KimNotes.Windows.Presentation;
using KimNotes.Windows.Summary;
using Newtonsoft.Json.Linq;

internal static class WorkSummaryRegression
{
    private static void Check(bool valid, string message)
    {
        if (valid) return;
        Console.Error.WriteLine("FAIL " + message);
        throw new InvalidOperationException(message);
    }

    private static void VerifyTextLimits()
    {
        string emoji = char.ConvertFromUtf32(0x1f600);
        Check(SummaryText.CountTrimmed("  " + new string('字', 19999) + emoji + "\n") == SummaryText.MaxMaterials &&
            SummaryText.CountTrimmed(new string('a', 255) + emoji) == SummaryText.MaxSearch,
            "Count Unicode code points after trimming materials and searches");
        var section = new SummaryTemplateSection { Heading = new string('项', 23) + emoji, Tip = new string('文', 119) + emoji };
        var draft = new SummaryTemplate { Name = new string('名', 31) + emoji, Sections = { section } };
        Check(SummaryText.TemplateLimit(draft) == null, "Template fields accept 32, 24 and 120 code points");
        section.Tip += "!";
        Check(SummaryText.TemplateLimit(draft) != null, "A template tip over 120 code points blocks save");
        section.Tip = "";
        section.Heading += "!";
        Check(SummaryText.TemplateLimit(draft) != null, "A heading over 24 code points blocks save");
        section.Heading = "模块";
        draft.Name += "!";
        Check(SummaryText.TemplateLimit(draft) != null, "A name over 32 code points blocks save");
    }

    private static void VerifyCustomSpanRules()
    {
        var quota = new SummaryQuotaSnapshot
        {
            Today = "2026-12-20",
            Daily = new SummaryQuotaPool { Available = 1, CycleDays = 1 },
            Weekly = new SummaryQuotaPool { Available = 0, CycleDays = 6, ResetOn = "2026-12-26" },
            Monthly = new SummaryQuotaPool { Available = 1, CycleDays = 25 },
            Bonus = 2
        };

        var d1 = WorkSummaryRanges.ResolveQuota(SummaryDimensions.Custom, new DateTime(2026, 12, 20), new DateTime(2026, 12, 20), quota);
        Check(d1.CostPool == SummaryDimensions.Daily && d1.SpanDays == 1 && !d1.OverSpan && d1.PeriodicAvailable == 1, "1-day custom span maps to daily pool");

        var d2 = WorkSummaryRanges.ResolveQuota(SummaryDimensions.Custom, new DateTime(2026, 12, 19), new DateTime(2026, 12, 20), quota);
        Check(d2.CostPool == SummaryDimensions.Weekly && d2.SpanDays == 2 && d2.PeriodicAvailable == 0 && d2.BonusAvailable == 2 && d2.CanGenerate, "2-day custom span maps to weekly pool and falls back to bonus");

        var d7 = WorkSummaryRanges.ResolveQuota(SummaryDimensions.Custom, new DateTime(2026, 12, 14), new DateTime(2026, 12, 20), quota);
        Check(d7.CostPool == SummaryDimensions.Weekly && d7.SpanDays == 7, "7-day custom span maps to weekly pool");

        var d8 = WorkSummaryRanges.ResolveQuota(SummaryDimensions.Custom, new DateTime(2026, 12, 13), new DateTime(2026, 12, 20), quota);
        Check(d8.CostPool == SummaryDimensions.Monthly && d8.SpanDays == 8 && d8.PeriodicAvailable == 1, "8-day custom span (>7 days) maps to monthly pool");

        var d31 = WorkSummaryRanges.ResolveQuota(SummaryDimensions.Custom, new DateTime(2026, 11, 20), new DateTime(2026, 12, 20), quota);
        Check(d31.CostPool == SummaryDimensions.Monthly && d31.SpanDays == 31 && !d31.OverSpan, "31-day custom span stays within monthly limit");

        var d32 = WorkSummaryRanges.ResolveQuota(SummaryDimensions.Custom, new DateTime(2026, 11, 19), new DateTime(2026, 12, 20), quota);
        Check(d32.OverSpan && !d32.CanGenerate, "32-day custom span is blocked by max span guard");

        Check(WorkSummaryRanges.LatestCustomEnd(new DateTime(2024, 2, 1)) == new DateTime(2024, 3, 2),
            "Custom calendar counts leap day and both endpoints");
        Check(WorkSummaryRanges.LatestCustomEnd(DateTime.MaxValue) == DateTime.MaxValue.Date,
            "Calendar limit stays within the last supported year");

        Console.WriteLine("PASS custom span & quota resolution rules");
    }

    private static void VerifyStoreIsolationAndTemplates(NoteRepository repo)
    {
        int notesBefore = repo.VisibleFiles().Length;
        var store = new WorkSummaryStore();
        Check(store.AllTemplates().Count == 12, "12 built-in templates across 4 stages");

        // Signed-out session never writes any cache file to disk.
        store.SwitchUserAndLoadCache(null);
        store.ApplyCloudLibrary(null, new SummaryLibrarySnapshot());
        Check(!Directory.Exists(WorkSummaryStore.CacheDirectory) || Directory.GetFiles(WorkSummaryStore.CacheDirectory, "cache-*.json").Length == 0,
            "Signed-out session creates zero local cache files");

        // User A cloud snapshot writes an isolated per-user read-only cache file.
        var createdTpl = new SummaryTemplate
        {
            Id = "11111111-1111-1111-1111-111111111111",
            Dimension = SummaryDimensions.Weekly,
            Name = "测试版本值守",
            Sections = new List<SummaryTemplateSection>
            {
                new SummaryTemplateSection { Heading = "版本交付", Format = SummaryFormats.Numbered, Tip = "交付内容" },
                new SummaryTemplateSection { Heading = "线上风险", Format = SummaryFormats.Bullet, Tip = "风险点" }
            }
        };
        var recA = new SavedWorkSummary
        {
            Id = "22222222-2222-2222-2222-222222222222",
            UserId = "user-a",
            Dimension = SummaryDimensions.Weekly,
            TemplateName = "标准周报",
            StartDate = "2026-12-14",
            EndDate = "2026-12-20",
            SavedAtUtc = DateTime.UtcNow,
            Content = "【本周完成】\n1. A的周报"
        };
        store.ApplyCloudLibrary("user-a", new SummaryLibrarySnapshot
        {
            DefaultTemplates = new Dictionary<string, string>
            {
                { SummaryDimensions.Daily, "bd1" },
                { SummaryDimensions.Weekly, createdTpl.Id },
                { SummaryDimensions.Monthly, "bm1" },
                { SummaryDimensions.Custom, "bc1" }
            },
            CustomTemplates = new List<SummaryTemplate> { createdTpl },
            Histories = new List<SavedWorkSummary> { recA }
        });
        Check(store.GetDefaultTemplateId(SummaryDimensions.Weekly) == createdTpl.Id, "Default template updated from cloud snapshot");
        Check(File.Exists(WorkSummaryStore.CacheFilePathForUser("user-a")), "Per-user cache file created for User A");

        // Deleting custom template with server fallback defaults restores built-in bw1.
        store.ApplyDeletedTemplate(createdTpl.Id, new Dictionary<string, string>
        {
            { SummaryDimensions.Daily, "bd1" },
            { SummaryDimensions.Weekly, "bw1" },
            { SummaryDimensions.Monthly, "bm1" },
            { SummaryDimensions.Custom, "bc1" }
        });
        Check(store.GetDefaultTemplateId(SummaryDimensions.Weekly) == "bw1", "Deleting default custom template restores built-in default");

        // Switching to User B loads an isolated empty cache and never sees User A's records or templates.
        store.SwitchUserAndLoadCache("user-b");
        Check(store.ListHistories().Count == 0 && store.AllTemplates().Count == 12, "User B never sees User A's cached summaries or custom templates");

        // Switching back to User A restores User A's read-only cache snapshot.
        store.SwitchUserAndLoadCache("user-a");
        Check(store.ListHistories().Count == 1 && store.ListHistories()[0].Id == recA.Id, "User A read-only cache reloads intact");
        Check(repo.VisibleFiles().Length == notesBefore, "Saved summaries never enter sticky note repository or NoteCatalogWindow");

        string cacheA = WorkSummaryStore.CacheFilePathForUser("user-a");
        if (File.Exists(cacheA)) File.Delete(cacheA);
        Console.WriteLine("PASS cloud-authoritative store, per-user read-only cache isolation, and zero note pollution");
    }

    private static void VerifyTextPreview()
    {
        // Split a control word over the read boundary. Escaped paths and braces
        // must survive while the picture, fallback and embedded object do not.
        string rtf = @"{\rtf1\ansi C:\\bin\\pict\{ok\}".PadRight(8189) +
            @"{\PiCt\pngblip " + new string('a', 25000) + @"}{\*\shppict{\pict 0102}}" +
            @"{\nonshppict{\pict 0000}}{\object hidden}AFTER \'41}";
        using (var input = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(rtf)))
        {
            string text = NoteDocumentRtf.ReadPreviewText(input);
            Check(text.Contains(@"C:\bin\pict{ok}") && text.Contains("[图片][图片]AFTER A") && !text.Contains("hidden"),
                "Catalog preview keeps escaped text and a single placeholder per visible picture");
            input.Position = 0;
            var doc = NoteDocumentRtf.ReadTextOnlyDocument(input);
            text = new TextRange(doc.ContentStart, doc.ContentEnd).Text;
            Check(text.Contains("AFTER A") && !text.Contains("[图片]") && !text.Contains("hidden"), "Text-only image omission");
        }
        foreach (string invalid in new[] { @"{\rtf1{\pict\bin3 abc}}", @"{\rtf1{\pict 00}", @"{\rtf1\pict 00}" })
        {
            try
            {
                using (var input = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(invalid))) NoteDocumentRtf.ReadPreviewText(input);
                throw new Exception("Invalid RTF accepted for preview");
            }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("PASS streamed preview boundaries, escaped paths, image groups and invalid RTF");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static BitmapSource ScaledPreview(BitmapSource image, out WeakReference original)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var encoded = new MemoryStream())
        {
            png.Save(encoded);
            var bytes = encoded.ToArray();
            original = new WeakReference(bytes);
            return NoteImages.DecodeScaledBitmapSource(bytes, false, 120);
        }
    }

    private static void VerifyMultimodalCollectorAndSourceSync(NoteWorkspace workspace)
    {
        var repo = workspace.Repository;
        string textNotePath = repo.NewPath();
        var boldRun = new Run("核心结论：") { FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.Crimson };
        var doc1 = new FlowDocument(new Paragraph { Inlines = { boldRun, new Run("完成跨端主题色与工作总结联调") } });
        doc1.Blocks.Add(new Paragraph());
        doc1.Blocks.Add(new Paragraph(new Run("补齐单元测试")));
        doc1.Blocks.Add(new Paragraph(new Run("下一步验证上线流程")));
        repo.Save(textNotePath, doc1, NoteDocumentRtf.PreviewText(doc1), new NoteMetadata { ThemeId = 15 });

        var segs = WorkSummaryCollector.ExtractSingleLinePreview(workspace, textNotePath);
        Check(segs.Any(s => s.Bold && s.Foreground != null && s.Text.Contains("核心结论")), "Preview preserves bold and explicit emphasis ink");
        string previewText = string.Concat(segs.Select(s => s.Text));
        Check(!previewText.Contains("\n") && !previewText.Contains("\r") && previewText.Contains("补齐单元测试") &&
            previewText.Contains("下一步验证上线流程"), "Rich preview flattens paragraphs without dropping later text");

        // Pure-image note (embedded PNG bitmap, zero body text)
        string imgNotePath = repo.NewPath();
        var bmp = new WriteableBitmap(320, 200, 96, 96, PixelFormats.Bgra32, null);
        byte[] pixels = new byte[320 * 200 * 4];
        for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 220; pixels[i + 1] = 140; pixels[i + 2] = 60; pixels[i + 3] = 255; }
        bmp.WritePixels(new Int32Rect(0, 0, 320, 200), pixels, 320 * 4, 0);
        WeakReference original;
        var thumbnail = ScaledPreview(bmp, out original);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(!original.IsAlive && thumbnail.IsFrozen && thumbnail.PixelWidth == 120 && thumbnail.PixelHeight == 75,
            "Cached thumbnail does not retain compressed source bytes");
        var sample = new byte[4];
        new FormatConvertedBitmap(thumbnail, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(10, 10, 1, 1), sample, 4, 0);
        Check(sample.SequenceEqual(new byte[] { 220, 140, 60, 255 }), "Preview pixels survive release of the original image");
        var wpfImage = new System.Windows.Controls.Image { Width = 160, Height = 100 };
        var doc2 = new FlowDocument(new Paragraph(new InlineUIContainer(wpfImage)));
        NoteBitmap.Attach(doc2, wpfImage, bmp);
        repo.Save(imgNotePath, doc2, NoteDocumentRtf.PreviewText(doc2), new NoteMetadata { ThemeId = 15 });

        // Two-image note to visually check thumbnail "+1" multi-image indicator
        string twoImgNotePath = repo.NewPath();
        var bmp2 = new WriteableBitmap(200, 140, 96, 96, PixelFormats.Bgra32, null);
        byte[] px2 = new byte[200 * 140 * 4];
        for (int i = 0; i < px2.Length; i += 4) { px2[i] = 90; px2[i + 1] = 170; px2[i + 2] = 110; px2[i + 3] = 255; }
        bmp2.WritePixels(new Int32Rect(0, 0, 200, 140), px2, 200 * 4, 0);
        var wpfImgA = new System.Windows.Controls.Image { Width = 120, Height = 80 };
        var wpfImgB = new System.Windows.Controls.Image { Width = 120, Height = 80 };
        var doc3 = new FlowDocument(new Paragraph { Inlines = { new Run("多图联调记录："), new InlineUIContainer(wpfImgA), new InlineUIContainer(wpfImgB) } });
        NoteBitmap.Attach(doc3, wpfImgA, bmp);
        NoteBitmap.Attach(doc3, wpfImgB, bmp2);
        repo.Save(twoImgNotePath, doc3, NoteDocumentRtf.PreviewText(doc3), new NoteMetadata { ThemeId = 15 });

        var today = DateTime.Today;
        var tDone = TodoStore.AddDetailed("发布候选版安装包", today, RepeatRule.None, TodoPriority.Important, false);
        TodoStore.SetDone(tDone, true);
        TodoStore.AddDetailed("未设提醒日期的待办项", null, RepeatRule.None, TodoPriority.Normal, false);
        TodoStore.AddDetailed("上周遗留逾期项", today.AddDays(-10), RepeatRule.None, TodoPriority.Urgent, false);

        var collected = WorkSummaryCollector.Collect(workspace, today.AddDays(-6), today);
        Check(collected.Notes.Count >= 2, "Collected both text note and pure-image note");
        var pureImg = collected.Notes.FirstOrDefault(n => string.Equals(n.FilePath, imgNotePath, StringComparison.OrdinalIgnoreCase));
        Check(pureImg != null && pureImg.ImageCount == 1 && pureImg.IsPureImage, "Pure-image note recognized with ImageCount=1 and IsPureImage=true");

        var compressed = WorkSummaryCollector.ExtractCompressedImages(new List<SummarySourceNote> { pureImg });
        Check(compressed.Count == 1 && compressed[0].MimeType == "image/jpeg" && compressed[0].Base64.Length > 32, "Embedded RTF picture extracted and compressed to multimodal JPEG");

        var previews = WorkSummaryCollector.ExtractNotePreviewImages(pureImg.FilePath);
        Check(previews.Count == 1 && previews[0].PixelWidth > 0, "Preview thumbnail extracted for image-bearing note");
        var single = WorkSummaryCollector.ExtractSinglePreviewImage(pureImg.FilePath, 0);
        Check(single != null && single.PixelWidth > 0, "Full preview image extracted for lightbox");

        Check(collected.InRangeTodos.Any(t => t.Id == tDone.Id && t.Done && t.Text == tDone.Text), "Completed todo collected in range");
        Check(collected.ExtraTodos.Any(t => !t.Due.HasValue && t.StatusKey(today) == "active") &&
            collected.ExtraTodos.Any(t => t.Due.HasValue && t.StatusKey(today) == "overdue"),
            "Undated tasks stay active and optional, past due tasks stay overdue");
        var nine = today.AddHours(9);
        var scheduled = new SummarySourceTodo { Due = nine };
        Check(scheduled.StatusKey(nine.AddTicks(-1)) == "active" && scheduled.StatusKey(nine) == "overdue" &&
            scheduled.StatusKey(nine.AddHours(5)) == "overdue" && scheduled.StatusKey(nine.AddHours(5), true) == "done",
            "Deadline is inclusive down to the time of day and completion takes precedence");

        string hash;
        WorkSummaryCollector.OpenSourceNote(workspace, textNotePath, out hash);
        WorkSummaryCollector.UpdateSourceNoteDocument(workspace, textNotePath,
            new FlowDocument(new Paragraph(new Run("完成工作总结模块联调。"))), hash);
        string reloaded = repo.ReadPreview(textNotePath).Trim();
        Check(reloaded == "完成工作总结模块联调。", "UpdateSourceNoteDocument atomically updates text-only source note");

        Console.WriteLine("PASS multimodal collector, image compression, todo separation, and source note sync");
    }

    private static void RenderSnapshot(FrameworkElement element, double width, double height, string outPath)
    {
        element.Measure(new System.Windows.Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();
        if (string.IsNullOrEmpty(outPath)) return;
        var rtb = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(outPath));
        using (var fs = File.Create(outPath))
            enc.Save(fs);
    }

    // Sample the rendered edge, not just its brush. A 1 DIP layout inset used to
    // expose the undimmed surface under the sidebar and the modal scrim.
    private static void CheckWindowEdges(WorkSummaryWindow win, string state)
    {
        var root = (FrameworkElement)win.Content;
        root.UpdateLayout();
        foreach (int dpi in new[] { 96, 120, 144, 192 })
        {
            int w = (int)Math.Round(root.ActualWidth * dpi / 96);
            int h = (int)Math.Round(root.ActualHeight * dpi / 96);
            var image = new RenderTargetBitmap(w, h, dpi, dpi, PixelFormats.Pbgra32);
            image.Render(root);
            var pixels = new byte[w * h * 4];
            image.CopyPixels(pixels, w * 4, 0);
            Action<int, int, int, int> check = (x, y, dx, dy) =>
            {
                int start = (y * w + x) * 4, step = (dy * w + dx) * 4;
                int reference = start + step * (dpi / 24);
                for (int i = 0; i < 3; i++)
                for (int channel = 0; channel < 4; channel++)
                    Check(Math.Abs(pixels[start + step * i + channel] - pixels[reference + channel]) <= 17,
                        state + " has exposed background at " + x + "," + y + " (" + dpi + " DPI)");
            };
            check(w / 2, 0, 0, 1);
            check(0, h / 2, 1, 0);
            check(w - 1, h / 2, -1, 0);
            check(w / 8, h - 1, 0, -1);
            check(3 * w / 4, h - 1, 0, -1);
        }
    }

    private const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static T Field<T>(WorkSummaryWindow win, string name)
    {
        return (T)typeof(WorkSummaryWindow).GetField(name, flags).GetValue(win);
    }

    private static void Invoke(WorkSummaryWindow win, string name, params object[] args)
    {
        typeof(WorkSummaryWindow).GetMethod(name, flags).Invoke(win, args);
    }

    // Hit-test the actual offscreen row, including whitespace and non-interactive labels.
    private static ButtonBase RowAction(FrameworkElement row, double x)
    {
        DependencyObject hit = null;
        VisualTreeHelper.HitTest(row,
            v => v is UIElement && !((UIElement)v).IsHitTestVisible
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
            r => { hit = r.VisualHit; return HitTestResultBehavior.Stop; },
            new PointHitTestParameters(new System.Windows.Point(x, row.ActualHeight / 2)));
        while (hit != null && !(hit is ButtonBase)) hit = VisualTreeHelper.GetParent(hit);
        return (ButtonBase)hit;
    }

    private static void CheckHistoryNav(WorkSummaryWindow win)
    {
        var history = Field<Dictionary<string, RadioButton>>(win, "navButtons")["history"];
        Check(Visuals<TextBlock>(history).Select(t => t.Text).SequenceEqual(new[] { "历史记录" }),
            "History navigation shows its label without a count");
    }

    private static RadioButton MaterialTab(WorkSummaryWindow win, string name)
    {
        return Field<StackPanel>(win, "materialTabs").Children.OfType<RadioButton>()
            .Single(tab => AutomationProperties.GetName(tab) == name);
    }

    private static void VerifyMaterialTabs(NoteWorkspace workspace, string renderDir)
    {
        DesktopCardTheme.Apply(12);
        using (var session = new WorkSummarySession(workspace, null, null))
        {
            var win = new WorkSummaryWindow(session);
            try
            {
                Invoke(win, "NavigateSidebar", SummaryDimensions.Monthly);
                var scope = new SummaryCollectedScope();
                var today = DateTime.Today;
                var previewFolder = Path.Combine(Environment.GetEnvironmentVariable("KIMNOTES_DATA_DIR"), "material-preview");
                string[] notes = {
                    "注册验证与邀请赠送\r\n\r\n已确认赠送规则，待补充邀请码失效和重复注册时的提示。",
                    "试点门店回访，收集了三条关于导出流程的建议",
                    "帮助中心更新了自选导出字段的图文教程，补充了按门店筛选和保存常用模板的操作示例。下周邀请三家试点门店照着教程完成第一次导出，重点记录筛选条件和字段排序是否容易找到。",
                    "登录页在 Edge 和 Chrome 下的兼容性测试通过",
                    "修复重复提交\n连续点击导出只会生成一个文件。\n已补充回归用例。",
                    "与财务核对跨月退款的统计口径",
                    "条码识别回归，已覆盖空值和超长数字", "新用户引导文案定稿，准备交付设计",
                    "晨会纪要，优先处理收银台断网重试", "调整移动端筛选面板的默认排序",
                    "门店培训材料增加三组操作示例", "核对导入模板中的必填字段", "订单列表增加按地区筛选",
                    "梳理客服反馈和常见问题", "补充打印机离线时的处理步骤", "库存盘点页面第一轮评审",
                    "合并两项重复的数据校验", "对账单样式调整完成", "整理本月产品演示素材",
                    "跟进试用账号开通进度", "同步下阶段排期与人员安排", "月初计划及验收标准"
                };
                string[] todos = { "复核登录页面兼容性", "更新门店培训手册\n补上导出示例和常见问题，发给本周新加入的门店。",
                    "确认退款样例", "回访南区试点门店，确认新版导出功能是否方便使用，记录店员反馈，整理成下周评审清单，重点关注筛选条件保存和自选字段排序的实际使用情况，并核对导出文件的格式。",
                    "整理用户反馈", "补录操作演示视频", "检查发票打印格式", "准备下月需求评审" };
                for (int i = 0; i < notes.Length; i++)
                    scope.Notes.Add(new SummarySourceNote { FilePath = Path.Combine(previewFolder, i + ".rtf"),
                        UpdatedAt = today.AddDays(-Math.Min(today.Day - 1, i / 2)), OriginalText = notes[i] });
                for (int i = 0; i < todos.Length; i++)
                    (i < 3 ? scope.InRangeTodos : scope.ExtraTodos).Add(new SummarySourceTodo { Id = i + 1, Text = todos[i], Created = today.AddDays(-3),
                        Done = i < 2, DoneAt = i < 2 ? today.AddDays(-i) : (DateTime?)null, Due = i < 6 ? today.AddDays(4 - i) : (DateTime?)null });
                typeof(WorkSummaryWindow).GetField("currentScope", flags).SetValue(win, scope);
                var picked = Field<HashSet<string>>(win, "checkedNotes");
                var tasks = Field<HashSet<int>>(win, "checkedTodos");
                Invoke(win, "ResetMaterialSelection");
                Invoke(win, "RenderAll");

                var root = (FrameworkElement)win.Content;
                var scroll = Field<ScrollViewer>(win, "contentScroll");
                Action<string> render = name =>
                {
                    RenderSnapshot(root, 800, 540, null);
                    root.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(root.UpdateLayout));
                    RenderSnapshot(root, 800, 540, name == null || string.IsNullOrEmpty(renderDir) ? null :
                        Path.Combine(renderDir, "wpf-summary-material-" + name + ".png"));
                };
                Func<string, int> rows = kind => Visuals<Button>(scroll).Count(b => AutomationProperties.GetName(b) == "查看和编辑" + kind);
                var all = Field<CheckBox>(win, "materialSelectAll");
                Action selectAll = () => typeof(CheckBox).GetMethod("OnClick", flags).Invoke(all, null);
                double rowHeight = 0;
                Action<string, int> verifyPreviews = (kind, count) =>
                {
                    var active = MaterialTab(win, kind);
                    var nav = Field<Dictionary<string, RadioButton>>(win, "navButtons").Values.Single(b => b.IsChecked == true);
                    var inactive = MaterialTab(win, kind == "便签" ? "待办" : "便签");
                    var marker = (Border)active.Template.FindName("Marker", active);
                    var flag = (Border)nav.Template.FindName("Flag", nav);
                    Check(active.Foreground == root.FindResource(DesktopCardTheme.Accent) && active.FontWeight == FontWeights.SemiBold &&
                        nav.Foreground == active.Foreground && Visuals<System.Windows.Shapes.Path>(nav).First().Stroke == nav.Foreground &&
                        inactive.Foreground == root.FindResource(DesktopCardTheme.Icon) &&
                        marker.Visibility == Visibility.Visible && marker.Background == active.Foreground &&
                        marker.ActualWidth < active.ActualWidth && flag.Visibility == Visibility.Visible &&
                        ((Border)inactive.Template.FindName("Marker", inactive)).Visibility == Visibility.Hidden,
                        "Only the active material has an underline and the current page has a matching side marker");
                    foreach (var tab in new[] { active, inactive })
                    {
                        var value = Visuals<TextBlock>(tab).Single(t => t.Text.Contains("/"));
                        var badge = (Border)value.Parent;
                        Check(badge.Background == root.FindResource(tab == active ? DesktopCardTheme.Accent : DesktopCardTheme.TodoRowSeparator) &&
                            value.Foreground == root.FindResource(tab == active ? DesktopCardTheme.PrimaryInk : DesktopCardTheme.Icon) &&
                            badge.ActualWidth >= value.ActualWidth && badge.ActualHeight >= value.ActualHeight,
                            "Material count follows the selected tab and fits its badge");
                    }
                    var entries = Visuals<Button>(scroll).Where(b => AutomationProperties.GetName(b) == "查看和编辑" + kind).ToList();
                    if (rowHeight == 0) rowHeight = entries.First().ActualHeight;
                    Check(entries.Count == count && entries.All(b => Math.Abs(b.ActualHeight - rowHeight) < 1),
                        "Notes and todos share the same row height");
                    var previews = Visuals<TextBlock>(scroll).Where(t => t.TextTrimming == TextTrimming.CharacterEllipsis).ToList();
                    Check(previews.Count == count && previews.All(t => t.TextWrapping == TextWrapping.NoWrap &&
                        !t.Text.Contains("\n") && !t.Text.Contains("\r") && t.ActualHeight < rowHeight) &&
                        previews.Any(t => t.Text.Contains(kind == "便签" ? "已补充回归用例" : "补上导出示例")),
                        "Material previews join lines and trim overflow on one line");
                };
                render("notes");
                verifyPreviews("便签", notes.Length);
                CheckHistoryNav(win);
                var notesCard = (FrameworkElement)scroll.Content;
                var bar = Visuals<ScrollBar>(scroll).Single(b => b.Orientation == Orientation.Vertical);
                var grip = ((Track)bar.Template.FindName("PART_Track", bar)).Thumb;
                double noteWidth = notesCard.ActualWidth;
                double gap = grip.TranslatePoint(new System.Windows.Point(0, 0), notesCard).X - noteWidth;
                Check(gap >= -1 && gap <= 1 && grip.ActualHeight >= 35 && grip.Visibility == Visibility.Visible,
                    "Material scrollbar sits beside the card and keeps a usable grip");
                var tabs = Field<StackPanel>(win, "materialTabs");
                Check(!scroll.IsAncestorOf(tabs) && !scroll.IsAncestorOf(all) && all.IsChecked == true &&
                    MaterialTab(win, "便签").IsChecked == true && rows("便签") == 22 && rows("待办") == 0, "Fixed tabs and one note list");
                Check(Visuals<TextBlock>(MaterialTab(win, "便签")).Any(t => t.Text == "22/22") &&
                    Visuals<TextBlock>(MaterialTab(win, "待办")).Any(t => t.Text == "3/8"), "Both material counts are visible together");
                var supplement = Field<Border>(win, "supplementHost");
                Check(supplement.Visibility == Visibility.Collapsed, "Supplement initially collapsed");
                scroll.ScrollToVerticalOffset(280);
                render(null);
                double offset = scroll.VerticalOffset;
                MaterialTab(win, "待办").IsChecked = true;
                render("todos");
                verifyPreviews("待办", todos.Length);
                Check(Math.Abs(((FrameworkElement)scroll.Content).ActualWidth - noteWidth) < 1 &&
                    scroll.ScrollableHeight == 0 && grip.Visibility == Visibility.Hidden,
                    "Short material tab hides the grip without moving the card edge");
                var checks = Visuals<CheckBox>(scroll).ToList();
                Check(all.IsChecked == null && checks.All(c => c.Style == all.Style) &&
                    ((Border)all.Template.FindName("Dash", all)).Visibility == Visibility.Visible,
                    "Partial selection uses the same themed checkbox with a dash");
                var todoRows = Visuals<Button>(scroll).Where(b => AutomationProperties.GetName(b) == "查看和编辑待办").ToList();
                for (int i = 0; i < todoRows.Count; i++)
                {
                    var todo = scope.AllTodos[i];
                    var row = VisualTreeHelper.GetParent(todoRows[i]);
                    var labels = Visuals<TextBlock>(row).ToList();
                    string status = todo.StatusKey(DateTime.Now);
                    var badge = labels.Single(t => t.Text == SummarySourceTodo.StatusLabel(status));
                    if (!todo.Due.HasValue && !todo.Done)
                        Check(badge.Text == "进行中" && labels.All(t => t.Text == todo.Text || t.Text == "进行中" || t.Text == ""),
                            "Undated tasks show active without a date placeholder");
                    else
                    {
                        var date = labels.Single(t => t.Text == todo.DateForStatus(status));
                        Check(date.TranslatePoint(new System.Windows.Point(date.ActualWidth, 0), badge).X < 0,
                            "Todo date appears before its status with a gap");
                    }
                }
                Check(offset > 0 && scroll.VerticalOffset == 0 && rows("便签") == 0 && rows("待办") == 8 &&
                    picked.Count == 22 && tasks.SetEquals(new[] { 1, 2, 3 }), "Independent todo list preserves both selections");
                var dueTimer = Field<DispatcherTimer>(win, "todoDueTimer");
                Check(dueTimer.IsEnabled, "Visible tasks schedule the next deadline");
                var crossing = scope.InRangeTodos.First(t => !t.Done);
                int overdueCount = Visuals<TextBlock>(scroll).Count(t => t.Text == "已逾期");
                crossing.Due = DateTime.Now.AddMilliseconds(400);
                Invoke(win, "RenderAll");
                PumpUntil(() => Visuals<TextBlock>(scroll).Count(t => t.Text == "已逾期") == overdueCount + 1);
                Check(tasks.SetEquals(new[] { 1, 2, 3 }), "Reaching the deadline preserves report selection");
                selectAll();
                Check(all.IsChecked == true && tasks.Count == 8 && picked.Count == 22, "Select remaining todos");
                selectAll();
                Check(all.IsChecked == false && tasks.Count == 0 && picked.Count == 22, "Deselect only todos");
                Check(Visuals<TextBlock>(scroll).Where(t => t.TextTrimming == TextTrimming.CharacterEllipsis).All(t =>
                    t.Opacity == 1 && t.Foreground == t.FindResource(DesktopCardTheme.Ink)),
                    "Excluded material keeps its readable foreground");
                MaterialTab(win, "便签").IsChecked = true;
                render(null);
                Check(!dueTimer.IsEnabled, "No deadline timer while viewing notes");
                Check(Math.Abs(offset - scroll.VerticalOffset) < 1 && tasks.Count == 0 && picked.Count == 22, "Restore note scroll and selection");
                Invoke(win, "ToggleSupplement");
                render(null);
                Check(supplement.Visibility == Visibility.Visible && Field<TextBox>(win, "liveSupBox").ActualHeight > 0, "Supplement opens on demand");
                var input = Field<TextBox>(win, "liveSupBox");
                input.Text = "下阶段重点是上线准备";
                MaterialTab(win, "待办").IsChecked = true;
                Invoke(win, "ToggleSupplement");
                Check(supplement.Visibility == Visibility.Collapsed && Materials(win).Supplement == input.Text,
                    "Switching tabs and collapsing the supplement retains input");
                MaterialTab(win, "便签").IsChecked = true;
                render(null);
                double tabPosition = MaterialTab(win, "待办").TranslatePoint(new System.Windows.Point(), tabs).X;
                selectAll();
                render(null);
                Check(picked.Count == 0 && Math.Abs(tabPosition - MaterialTab(win, "待办").TranslatePoint(new System.Windows.Point(), tabs).X) < 1,
                    "Changing the selected count keeps the next tab in place");
                scope.Notes.Clear();
                Invoke(win, "ResetMaterialSelection");
                Invoke(win, "RenderAll");
                render(null);
                Check(MaterialTab(win, "待办").IsChecked == true && rows("待办") == 8 && tasks.Count == 3 &&
                    scroll.VerticalOffset == 0, "Empty note period opens on todos, selecting only those in range");
                for (int i = 9; i <= 1200; i++)
                    scope.ExtraTodos.Add(new SummarySourceTodo { Id = i, Text = "待办 " + i, Created = today });
                Invoke(win, "RenderAll");
                render(null);
                Check(rows("待办") < 50 && scroll.ScrollableHeight > 48000, "Full list extent with bounded visual rows");
                double initialWidth = MaterialTab(win, "待办").ActualWidth;
                selectAll();
                Check(tasks.Count == 1200, "Select all includes offscreen rows");
                scroll.ScrollToEnd();
                render("large-count");
                var countText = Field<TextBlock>(win, "todoCount");
                Check(countText.Text == "1200/1200" && Math.Abs(MaterialTab(win, "待办").ActualWidth - initialWidth) < 1 &&
                    countText.ActualWidth >= countText.DesiredSize.Width - 1,
                    "Four-digit counters stay readable without moving the tabs");
                Check(Visuals<TextBlock>(scroll).Any(t => t.Text == "待办 1200") && rows("待办") < 50, "Jump to the last item");
                var lastCheck = Visuals<CheckBox>(scroll).Last();
                Check(lastCheck.IsChecked == true, "Lazy rows reflect existing selection");
                typeof(CheckBox).GetMethod("OnClick", flags).Invoke(lastCheck, null);
                scroll.ScrollToVerticalOffset(20500);
                render(null);
                Check(Visuals<TextBlock>(scroll).Any(t => t.Text == "待办 501") && !tasks.Contains(1200) && all.IsChecked == null,
                    "Jump back to the middle preserves an offscreen change");
                selectAll();
                selectAll();
                scroll.ScrollToTop();
                render(null);
                Check(tasks.Count == 0 && Visuals<CheckBox>(scroll).All(c => c.IsChecked == false), "Clearing the tab updates offscreen rows");
                Console.WriteLine("PASS large material viewport, jumps, full selection and offscreen changes");
                Console.WriteLine("PASS independent material tabs, scoped selection and scroll restoration");
            }
            finally { win.Close(); }
        }
    }

    private static void VerifyMaterialRow(WorkSummaryWindow win, string kind, int index, Func<bool> included)
    {
        var overlay = Field<Border>(win, "materialOverlay");
        var content = Field<ScrollViewer>(win, "contentScroll");
        Func<FrameworkElement> currentRow = () =>
        {
            RenderSnapshot((FrameworkElement)win.Content, 800, 540, null);
            var open = Visuals<Button>(content).Where(b => AutomationProperties.GetName(b) == "查看和编辑" + kind).ElementAt(index);
            return (FrameworkElement)VisualTreeHelper.GetParent(open);
        };
        Action<ButtonBase> click = b => typeof(ButtonBase).GetMethod("OnClick", flags).Invoke(b, null);
        bool wasIncluded = included();
        var row = currentRow();
        var checkbox = RowAction(row, 20);
        Check(checkbox is CheckBox, kind + " checkbox hit target");
        click(checkbox);
        Check(included() != wasIncluded && overlay.Visibility == Visibility.Collapsed, kind + " checkbox only toggles inclusion");
        row = currentRow();
        var openRow = RowAction(row, 48);
        Check(openRow is Button && openRow == RowAction(row, row.ActualWidth / 2) &&
            openRow == RowAction(row, row.ActualWidth - 25), kind + " text, whitespace and metadata open the same editor");
        if (kind == "便签")
        {
            var thumb = Visuals<Button>(row).Single(b => AutomationProperties.GetName(b) == "预览图片");
            var center = thumb.TranslatePoint(new System.Windows.Point(thumb.ActualWidth / 2, thumb.ActualHeight / 2), row);
            Check(RowAction(row, center.X) == thumb, "Thumbnail is a separate click target");
            click(thumb);
            Check(Field<Border>(win, "imageLightbox").Visibility == Visibility.Visible &&
                overlay.Visibility == Visibility.Collapsed && included() != wasIncluded, "Thumbnail only previews the image");
            CheckWindowEdges(win, "Image preview");
            Invoke(win, "CloseImageLightbox");
        }
        click(openRow);
        Check(overlay.Visibility == Visibility.Visible && included() != wasIncluded, kind + " opening editor preserves selection");
        Invoke(win, "CloseMaterial");
        Check(openRow.Focusable && openRow.FocusVisualStyle == win.Resources["Settings.FormatFocus"] &&
            ((Border)openRow.Content).Background == System.Windows.Media.Brushes.Transparent,
            kind + " row keeps keyboard navigation separate from the hover fill after editor close");
        click(RowAction(row, 20));
        Check(included() == wasIncluded && overlay.Visibility == Visibility.Collapsed, kind + " checkbox restores selection");
    }

    private static CheckBox CheckMaterialSync(WorkSummaryWindow win, bool incognito = false)
    {
        var overlay = Field<Border>(win, "materialOverlay");
        var sync = Field<CheckBox>(win, "materialSync");
        var save = Field<Button>(win, "materialSave");
        var close = Visuals<Button>(overlay).Single(b => AutomationProperties.GetName(b) == "关闭");
        var title = Visuals<TextBlock>(overlay).Single(t => t.Text == "便签内容" || t.Text == "待办内容");
        Func<FrameworkElement, System.Windows.Point> left = control =>
            control.TranslatePoint(new System.Windows.Point(0, control.ActualHeight / 2), overlay.Child);
        Check(!save.IsEnabled && sync.Visibility == Visibility.Visible && sync.ActualHeight > 0 &&
            sync.IsChecked == !incognito && sync.IsEnabled == !incognito,
            "Sync is visible on open, checked by default, and disabled in incognito; save waits for edits");
        Check(((TextBlock)sync.Content).Text == "同步修改" &&
            AutomationProperties.GetName(sync) == "同步修改原" + title.Text.Substring(0, 2),
            "Sync has a compact caption and identifies the source to screen readers");
        Check(title.FontWeight == FontWeights.Normal && left(close).Y <= 18 &&
            Math.Abs(left(title).Y - left(close).Y) <= 2, "Compact header uses regular title text");
        Check(Math.Abs(left(sync).X - left(title).X) <= 2 && left(sync).X < 24 &&
            Math.Abs(left(sync).Y - left(save).Y) <= 2 && left(sync).Y > overlay.Child.RenderSize.Height - 32,
            "Both editors place sync on the lower left in line with the save action");
        var frame = Visuals<WindowFrame>(overlay).Single();
        Check(frame.CornerRadius == new CornerRadius(11) && frame.BorderBrush == NoteThemeBrushes.NoteEdge(DesktopCardTheme.Current),
            "Material editor uses the same outline as the window");
        return sync;
    }

    private static void ChooseCompletion(WorkSummaryWindow win, bool done)
    {
        var menu = (Border)typeof(WorkSummaryWindow).GetMethod("BuildTodoStatusMenu", flags).Invoke(win, null);
        var choices = Visuals<Button>(menu).ToArray();
        Check(choices.Select(b => AutomationProperties.GetName(b)).SequenceEqual(new[] { "未完成", "已完成" }),
            "Only completion is editable, not deadline status");
        typeof(ButtonBase).GetMethod("OnClick", flags).Invoke(choices[done ? 1 : 0], null);
    }

    private static SummaryMaterials Materials(WorkSummaryWindow win)
    {
        return Field<SummaryMaterials>(win, "materials");
    }

    private static void VerifyTodoDraft(WorkSummaryWindow win, SummarySourceTodo todo, string renderDir)
    {
        var root = (FrameworkElement)win.Content;
        var overlay = Field<Border>(win, "materialOverlay");
        Invoke(win, "OpenTodoEditor", todo);
        RenderSnapshot(root, 660, 460, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-todoedit.png"));
        CheckWindowEdges(win, "Todo editor");
        var sync = CheckMaterialSync(win);
        var input = Visuals<TextBox>(overlay).Single();
        Check(input.Text == todo.Text, "Single editor for todo content");
        var trigger = Field<Button>(win, "todoStatusTrigger");
        Check(overlay.Child.RenderSize.Height < 240, "Compact todo editor");
        Check(AutomationProperties.GetName(trigger) == "待办状态：已完成", "Status trigger reflects current completion state");
        Check(trigger.TranslatePoint(new System.Windows.Point(0, trigger.ActualHeight / 2), overlay.Child).Y <= 18 &&
            trigger.ActualHeight <= 26, "Status menu opens from the compact header");
        var save = Field<Button>(win, "materialSave");
        sync.IsChecked = false;
        input.Text = new string('项', 499) + char.ConvertFromUtf32(0x1f600);
        Check(save.IsEnabled, "A todo allows exactly 500 Unicode code points");
        input.Text += "字";
        Check(!save.IsEnabled && input.Text.EndsWith("字"), "Do not truncate an overlong todo");
        input.Text = todo.Text;
        Check(!save.IsEnabled, "Choosing where to save is not a content edit");
        ChooseCompletion(win, false);
        Check(AutomationProperties.GetName(trigger) == "待办状态：未完成" && save.IsEnabled && todo.Done,
            "Status is exclusive and stays local until saved");
        ChooseCompletion(win, true);
        Check(!save.IsEnabled && sync.Visibility == Visibility.Visible && sync.IsChecked == false,
            "Reverting status disables save without hiding or resetting sync");
        input.Text = "浏览器兼容性测试\r\n核对登录页在 Edge 和 Chrome 中的显示效果。";
        ChooseCompletion(win, false);
        RenderSnapshot(root, 660, 460, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-todo-modified.png"));
        Check(sync.IsChecked == false && sync.Visibility == Visibility.Visible, "Todo text and status preserve explicit sync opt-out");
        Invoke(win, "CommitMaterial");
        var stored = TodoStore.Find(todo.Id);
        Check(stored.Text == todo.Text && stored.Done && Materials(win).EffectiveTodoText(todo) == input.Text &&
            Materials(win).EffectiveTodoStatus(todo, todo.Due.Value.AddTicks(-1)) == "active" &&
            Materials(win).EffectiveTodoStatus(todo, todo.Due.Value) == "overdue", "Draft preserves completion choice and recalculates overdue status");
    }

    private static void VerifyMaterialIsolation(WorkSummaryWindow win, SummarySourceNote note, SummarySourceTodo todo)
    {
        var original = File.ReadAllBytes(note.FilePath);
        Invoke(win, "OpenNoteEditor", note);
        Field<CheckBox>(win, "materialSync").IsChecked = false;
        Field<RichTextBox>(win, "editingNoteRichBox").AppendText("仅周报");
        Invoke(win, "CommitMaterial");
        Invoke(win, "ToggleSupplement");
        Field<TextBox>(win, "liveSupBox").Text = "周报补充";
        var weekly = Materials(win);
        Check(weekly.EffectiveNoteText(note).Contains("仅周报") && weekly.EffectiveNoteRtf(note) != null &&
            !weekly.EffectiveTodoDone(todo), "Weekly material overrides include RTF and task completion");
        Invoke(win, "NavigateSidebar", SummaryDimensions.Daily);
        Check(Materials(win).IsEmpty && Materials(win).EffectiveNoteText(note) == note.OriginalText &&
            Materials(win).EffectiveNoteRtf(note) == null && Materials(win).EffectiveTodoText(todo) == todo.Text &&
            Materials(win).EffectiveTodoDone(todo) == todo.Done && Field<Border>(win, "supplementHost").Child == null,
            "Daily starts with the original note and task, no weekly text, images or supplement");
        Materials(win).SetTodoOverride(todo, "仅日报", false);
        var today = DateTime.Today;
        typeof(WorkSummaryWindow).GetField("periodAnchor", flags).SetValue(win, today.AddDays(-1));
        Invoke(win, "ReloadScope", true);
        Materials(win).Supplement = "昨日日报";
        Invoke(win, "ReloadScope", false);
        Check(Materials(win).Supplement == "昨日日报" && !Materials(win).HasTodoOverride(todo),
            "Refreshing sources after midnight preserves the displayed day");
        Invoke(win, "NavigateSidebar", SummaryDimensions.Daily);
        Check(Materials(win).EffectiveTodoText(todo) == "仅日报" && Materials(win).Supplement == "",
            "Re-selecting the report after midnight switches to today's draft");
        Invoke(win, "NavigateSidebar", SummaryDimensions.Custom);
        Invoke(win, "SetCustomRange", today, today);
        Check(Materials(win).IsEmpty, "Same date with a different report type does not share edits");
        Materials(win).SetTodoOverride(todo, "仅自定义", false);
        Invoke(win, "SetCustomRange", today.AddDays(-1), today);
        Check(Materials(win).IsEmpty, "Start date isolates overlapping custom reports");
        Materials(win).Supplement = "独立范围";
        Invoke(win, "SetCustomRange", today.AddDays(-1), today.AddDays(-1));
        Check(Materials(win).IsEmpty, "End date isolates overlapping custom reports");
        Invoke(win, "SetCustomRange", today, today);
        Check(Materials(win).EffectiveTodoText(todo) == "仅自定义" &&
            !Materials(win).HasTodoOverride(new SummarySourceTodo { Id = todo.Id, Created = todo.Created.AddDays(1) }),
            "Restores the exact range without applying drafts to a reused task ID");
        Invoke(win, "NavigateSidebar", SummaryDimensions.Weekly);
        Check(weekly == Materials(win) && weekly.Supplement == "周报补充" && weekly.HasTodoOverride(todo) &&
            original.SequenceEqual(File.ReadAllBytes(note.FilePath)), "Returning to the original scope restores only its draft");
        weekly.ClearNoteOverride(note);
        weekly.Supplement = "";
        Console.WriteLine("PASS report-local note, task and supplement drafts across overlapping ranges");
    }

    private static void VerifyCompletionToggle(WorkSummaryWindow win, SummarySourceTodo todo)
    {
        var overlay = Field<Border>(win, "materialOverlay");
        Check(TodoStore.Active().Any(t => t.Id == todo.Id) && !TodoStore.Done().Any(t => t.Id == todo.Id),
            "An open task belongs to the active group even if its deadline passed");
        Invoke(win, "OpenTodoEditor", todo);
        Check(AutomationProperties.GetName(Field<Button>(win, "todoStatusTrigger")) == "待办状态：未完成" &&
            !Field<Button>(win, "materialSave").IsEnabled, "Opening an incomplete task does not edit it");
        ChooseCompletion(win, true);
        Invoke(win, "CommitMaterial");
        var done = Field<SummaryCollectedScope>(win, "currentScope").InRangeTodos.Single(t => t.Id == todo.Id);
        Check(overlay.Visibility == Visibility.Collapsed && done.StatusKey(DateTime.Now) == "done" &&
            done.Due == todo.Due && done.DoneAt.HasValue && done.DateForStatus("done").Length > 0 &&
            done.DateForStatus("active") == todo.DateForStatus("active") &&
            TodoStore.Done().Any(t => t.Id == todo.Id && !t.IsOverdue), "Completion keeps the original deadline and moves to completed");
        Invoke(win, "OpenTodoEditor", done);
        ChooseCompletion(win, false);
        Invoke(win, "CommitMaterial");
        var reopened = TodoStore.Active().Single(t => t.Id == todo.Id);
        Check(overlay.Visibility == Visibility.Collapsed && !reopened.Done && reopened.Due == todo.Due &&
            !reopened.DoneAt.HasValue && reopened.Text == todo.Text && reopened.IsOverdue == (todo.StatusKey(DateTime.Now) == "overdue"),
            "Reopening restores the active group and derives overdue status without changing the deadline");
    }

    private static void VerifyWindowAndThemeFollowing(NoteWorkspace workspace, string renderDir)
    {
        DesktopCardTheme.Apply(15); // 素纸 (light)
        var session = new WorkSummarySession(workspace, null, null);
        session.Quota.Weekly.Available = 0;
        session.Quota.Weekly.ResetOn = DateTime.Today.AddDays(6).ToString("yyyy-MM-dd");
        session.Quota.Bonus = 2;

        // Seed a history entry in memory (as if synced from cloud) so history badge & views render real content
        session.Store.ApplyUpsertedRecord(new SavedWorkSummary
        {
            Id = "33333333-3333-3333-3333-333333333333",
            Dimension = SummaryDimensions.Weekly,
            TemplateName = "标准周报",
            StartDate = DateTime.Today.AddDays(-13).ToString("yyyy-MM-dd"),
            EndDate = DateTime.Today.AddDays(-7).ToString("yyyy-MM-dd"),
            SavedAtUtc = DateTime.UtcNow,
            Content = "【本周完成】\n1. 10 套主题配色与置顶图钉样式定稿\n\n【进行中】\n• 工作总结联调"
        });

        var win = new WorkSummaryWindow(session);
        var rootSurface = (FrameworkElement)win.Content;

        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-light.png"));
        CheckWindowEdges(win, "Main window");

        // Switch theme live to 墨灰 (14, dark) -> verify DynamicResource updates window background brush live!
        var lightBg = ((SolidColorBrush)((Border)win.Content).Background).Color;
        var windowFrame = ((Grid)((WindowFrame)win.Content).Child).Children.OfType<WindowFrame>().Single();
        Check(windowFrame.CornerRadius == new CornerRadius(11) &&
            windowFrame.BorderBrush == NoteThemeBrushes.NoteEdge(DesktopCardTheme.Current), "Work summary uses the light note outline");
        DesktopCardTheme.Apply(14); // 墨灰 (dark)
        Check(windowFrame.BorderBrush == NoteThemeBrushes.NoteEdge(DesktopCardTheme.Current), "Outline follows the dark note theme");
        var darkBg = ((SolidColorBrush)((Border)win.Content).Background).Color;
        Check(lightBg != darkBg && darkBg.R < 60, "WorkSummaryWindow follows sticky note theme live across light -> dark switch");

        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-dark.png"));

        // Exercise private navigation states via reflection to verify every page builds without layout exceptions
        DesktopCardTheme.Apply(15);
        var navMethod = typeof(WorkSummaryWindow).GetMethod("NavigateSidebar", BindingFlags.Instance | BindingFlags.NonPublic);
        var renderAll = typeof(WorkSummaryWindow).GetMethod("RenderAll", BindingFlags.Instance | BindingFlags.NonPublic);
        var pageField = typeof(WorkSummaryWindow).GetField("page", BindingFlags.Instance | BindingFlags.NonPublic);
        var menuField = typeof(WorkSummaryWindow).GetField("templateMenuOpen", BindingFlags.Instance | BindingFlags.NonPublic);
        var qpopField = typeof(WorkSummaryWindow).GetField("quotaPopupOpen", BindingFlags.Instance | BindingFlags.NonPublic);

        // Quota popover open
        var isSignedInMock = typeof(WorkSummaryClient); // check quota popover render directly
        qpopField.SetValue(win, true);
        renderAll.Invoke(win, null);
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-quota.png"));
        qpopField.SetValue(win, false);

        // Custom dimension with multi-stage template popover open
        navMethod.Invoke(win, new object[] { SummaryDimensions.Custom });
        var first = new DateTime(2025, 12, 16);
        Invoke(win, "SetCustomRange", first, new DateTime(2026, 1, 16));
        Check(Field<DateTime>(win, "customStart") == first && Field<DateTime>(win, "customEnd") == new DateTime(2026, 1, 15),
            "Selecting an earlier start date clamps the end to day 31 across the year boundary");
        Invoke(win, "SetCustomRange", first, first.AddDays(4));
        Check(Field<DateTime>(win, "customEnd") == first.AddDays(4), "A valid end date is retained");
        Invoke(win, "SetCustomRange", first, first.AddDays(-1));
        Check(Field<DateTime>(win, "customEnd") == first, "Moving the start past the end selects a single day");
        menuField.SetValue(win, true);
        renderAll.Invoke(win, null);
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-custom-menu.png"));
        menuField.SetValue(win, false);

        // History page
        navMethod.Invoke(win, new object[] { "history" });
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-history.png"));
        CheckHistoryNav(win);
        var header = Field<StackPanel>(win, "headerLeft");
        var historyTabs = Visuals<RadioButton>(header).ToArray();
        var search = Field<TextBox>(win, "historySearchInput");
        Check(historyTabs.Length == 5 && historyTabs.Single(t => t.IsChecked == true).Content.Equals("全部"),
            "History starts on the all filter");
        search.Text = "周报";
        historyTabs.Single(t => t.Content.Equals("周报")).IsChecked = true;
        DesktopCardTheme.Apply(14);
        RenderSnapshot(rootSurface, 660, 460, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-history-small.png"));
        var lastTab = historyTabs.Last();
        Check(lastTab.TranslatePoint(new System.Windows.Point(lastTab.ActualWidth, 0), rootSurface).X <
            search.TranslatePoint(new System.Windows.Point(0, 0), rootSurface).X && lastTab.ActualHeight == 32,
            "History filters fit beside search at minimum width");
        Check(Field<string>(win, "historyFilterDim") == SummaryDimensions.Weekly &&
            Field<TextBox>(win, "historySearchInput") == search && search.Text == "周报" &&
            Visuals<RadioButton>(header).SequenceEqual(historyTabs) && historyTabs.Count(t => t.IsChecked == true) == 1,
            "Switching history category retains the search field and filter controls");
        search.Clear();
        historyTabs[0].IsChecked = true;
        DesktopCardTheme.Apply(15);

        // Templates page
        navMethod.Invoke(win, new object[] { "templates" });
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-templates.png"));
        var templateTabs = Visuals<RadioButton>(header).ToArray();
        Check(templateTabs.Length == 4 && templateTabs.Last().IsChecked == true, "Templates follow the current dimension");
        var choices = Visuals<RadioButton>(Field<Border>(win, "contentFill")).ToList();
        var other = choices.First(t => t.IsChecked != true);
        other.IsChecked = true;
        RenderSnapshot(rootSurface, 800, 540, null);
        var chosenTemplate = Visuals<RadioButton>(Field<Border>(win, "contentFill")).Single(t => t.IsChecked == true);
        Check(AutomationProperties.GetName(chosenTemplate) == AutomationProperties.GetName(other) &&
            templateTabs.Last().IsChecked == true, "Selecting a template leaves its category active");
        templateTabs[0].IsChecked = true;
        Check(Field<string>(win, "templatePageDim") == SummaryDimensions.Daily &&
            Visuals<RadioButton>(header).SequenceEqual(templateTabs) && templateTabs.Count(t => t.IsChecked == true) == 1,
            "Template category switches without rebuilding the filter bar");
        templateTabs.Last().IsChecked = true;

        // Template edit page (with 4 sections to verify hidden scrollbar & aligned tray)
        var draftField = typeof(WorkSummaryWindow).GetField("editingTemplateDraft", BindingFlags.Instance | BindingFlags.NonPublic);
        draftField.SetValue(win, new SummaryTemplate
        {
            Dimension = SummaryDimensions.Custom,
            Name = "",
            Sections = new List<SummaryTemplateSection>
            {
                new SummaryTemplateSection { Heading = "核心完成", Format = SummaryFormats.Numbered, Tip = "列出完成事项与结果" },
                new SummaryTemplateSection { Heading = "待跟进", Format = SummaryFormats.Bullet, Tip = "进行中事项与风险" },
                new SummaryTemplateSection { Heading = "下步计划", Format = SummaryFormats.Numbered, Tip = "下一阶段安排" },
                new SummaryTemplateSection { Heading = "补充说明", Format = SummaryFormats.Paragraph, Tip = "其余信息" }
            }
        });
        pageField.SetValue(win, "tedit");
        renderAll.Invoke(win, null);
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-tedit.png"));
        var editBody = Field<Border>(win, "contentFill");
        var draft = (SummaryTemplate)draftField.GetValue(win);
        Check(Visuals<RadioButton>(editBody).Count(t => t.IsChecked == true) == 1 + draft.Sections.Count,
            "One report type and one format per section are selected independently");
        Visuals<RadioButton>(editBody).First(t => Equals(t.Content, SummaryFormats.Label(SummaryFormats.Paragraph))).IsChecked = true;
        RenderSnapshot(rootSurface, 800, 540, null);
        Check(draft.Sections[0].Format == SummaryFormats.Paragraph && draft.Sections[1].Format == SummaryFormats.Bullet &&
            draft.Dimension == SummaryDimensions.Custom, "Changing one format leaves other sections and the type intact");

        // Viewing/editing is modal. Neither opening nor cancelling changes selection or the source.
        navMethod.Invoke(win, new object[] { SummaryDimensions.Weekly });
        var scopeVal = Field<SummaryCollectedScope>(win, "currentScope");
        var picked = Field<HashSet<string>>(win, "checkedNotes");
        var before = picked.ToArray();
        var imgNote = scopeVal.Notes.First(n => n.ImageCount > 0);
        RenderSnapshot(rootSurface, 660, 460, null);
        Check(!Visuals<TextBlock>(rootSurface).Any(t => t.Text.Contains("发送至云端") || t.Text.Contains("张未纳入")),
            "Ordinary selections leave the date and material list adjacent");
        var imageCount = imgNote.ImageCount;
        imgNote.ImageCount = WorkSummaryCollector.MaxTotalImages + 1;
        renderAll.Invoke(win, null);
        RenderSnapshot(rootSurface, 660, 460, null);
        Check(Visuals<TextBlock>(rootSurface).Any(t => t.Text.Contains("张未纳入")), "Excess images still have an inline warning");
        imgNote.ImageCount = imageCount;
        renderAll.Invoke(win, null);
        var sampleTodo = scopeVal.AllTodos.First(t => t.Done);
        VerifyMaterialRow(win, "便签", scopeVal.Notes.IndexOf(imgNote), () => picked.Contains(imgNote.Key));
        MaterialTab(win, "待办").IsChecked = true;
        VerifyMaterialRow(win, "待办", scopeVal.AllTodos.IndexOf(sampleTodo), () => Field<HashSet<int>>(win, "checkedTodos").Contains(sampleTodo.Id));
        MaterialTab(win, "便签").IsChecked = true;
        Console.WriteLine("PASS separate material row, checkbox and image preview actions");
        Invoke(win, "OpenNoteEditor", imgNote);
        Check((string)pageField.GetValue(win) == "gen" && Field<Border>(win, "materialOverlay").Visibility == Visibility.Visible, "Overlay stays over materials");
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-edit-img.png"));
        CheckWindowEdges(win, "Note editor");
        CheckMaterialSync(win);
        var overlay = Field<Border>(win, "materialOverlay");
        Check(!Visuals<TextBlock>(overlay).Any(t => t.Text.StartsWith("含 ") && t.Text.EndsWith(" 图")),
            "Image notes omit the redundant image count in the editor header");
        Invoke(win, "CloseMaterial");
        VerifyCompletionToggle(win, scopeVal.ExtraTodos.First(t => !t.Due.HasValue));
        VerifyCompletionToggle(win, scopeVal.ExtraTodos.First(t => t.Due.HasValue));
        VerifyTodoDraft(win, sampleTodo, renderDir);
        VerifyMaterialIsolation(win, scopeVal.Notes.First(n => n.ImageCount == 0), sampleTodo);
        Invoke(win, "OpenTodoEditor", sampleTodo);
        RenderSnapshot(rootSurface, 660, 460, null);
        CheckMaterialSync(win);
        var todoInput = Visuals<TextBox>(overlay).Single();
        Check(todoInput.Text == Materials(win).EffectiveTodoText(sampleTodo), "Reopening a draft keeps its text but resets the sync default");
        var statusTrigger = Field<Button>(win, "todoStatusTrigger");
        ChooseCompletion(win, true);
        todoInput.Text = String.Concat(Enumerable.Repeat("复核安装测试记录。\r\n", 30));
        RenderSnapshot(rootSurface, 660, 460, null);
        Check(todoInput.ExtentHeight > todoInput.ViewportHeight &&
            statusTrigger.TranslatePoint(new System.Windows.Point(0, statusTrigger.ActualHeight), overlay).Y <=
                todoInput.TranslatePoint(new System.Windows.Point(0, 0), overlay).Y,
            "Long todo scrolls below the status controls");
        todoInput.Text = sampleTodo.Text + "，已核对";
        Invoke(win, "CommitMaterial");
        var stored = TodoStore.All.First(t => t.Id == sampleTodo.Id);
        Check(!Materials(win).HasTodoOverride(sampleTodo) && stored.Text == todoInput.Text && stored.Done && stored.Due == sampleTodo.Due &&
            stored.Priority == TodoPriority.Important, "Todo text edits preserve schedule, priority, and completion");
        Invoke(win, "OpenTodoEditor", sampleTodo);
        typeof(WorkSummaryWindow).GetField("editingTodoText", flags).SetValue(win, "stale todo");
        Invoke(win, "UpdateMaterialActions");
        Invoke(win, "CommitMaterial");
        Check(Field<Border>(win, "materialOverlay").Visibility == Visibility.Visible && stored.Text != "stale todo",
            "Obsolete task snapshot cannot overwrite the newer edit");
        Invoke(win, "CloseMaterial");
        Check(before.SequenceEqual(picked), "Viewing a note or todo must not toggle inclusion");
        var plain = scopeVal.Notes.First(n => n.ImageCount == 0);
        var original = File.ReadAllBytes(plain.FilePath);
        Invoke(win, "OpenNoteEditor", plain);
        var longEditor = Field<RichTextBox>(win, "editingNoteRichBox");
        RenderSnapshot(rootSurface, 660, 460, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-note-open.png"));
        CheckMaterialSync(win);
        double compactHeight = overlay.Child.RenderSize.Height;
        longEditor.AppendText(String.Concat(Enumerable.Repeat("\r\n核对试用反馈，整理下周的兼容性测试计划。", 40)));
        DesktopCardTheme.Apply(14);
        RenderSnapshot(rootSurface, 660, 460, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-long-note.png"));
        var save = Field<Button>(win, "materialSave");
        Check(overlay.Child.RenderSize.Height > compactHeight && longEditor.ExtentHeight > longEditor.ViewportHeight &&
            save.TranslatePoint(new System.Windows.Point(0, save.ActualHeight), overlay).Y < overlay.ActualHeight,
            "Long material scrolls inside the editor with save visible in the smallest window");
        longEditor.ScrollToEnd();
        RenderSnapshot(rootSurface, 660, 460, null);
        var vertical = Visuals<System.Windows.Controls.Primitives.ScrollBar>(longEditor).Single(b => b.Orientation == Orientation.Vertical);
        Check(longEditor.VerticalOffset > 0 && Math.Abs(vertical.Value - longEditor.VerticalOffset) < 1 &&
            Visuals<Border>(vertical).Any(b => b.ActualWidth > 0 && b.ActualWidth <= 5 && b.ActualHeight > 0),
            "Narrow vertical scroll thumb follows the editor position");
        DesktopCardTheme.Apply(15);
        Invoke(win, "CloseMaterial");
        Check(original.SequenceEqual(File.ReadAllBytes(plain.FilePath)) && !Materials(win).HasNoteOverride(plain), "Cancel discards the dialog only");
        Invoke(win, "OpenNoteEditor", plain);
        var input = Field<RichTextBox>(win, "editingNoteRichBox");
        RenderSnapshot(rootSurface, 800, 540, null);
        input.CaretPosition = input.Document.ContentEnd;
        input.BeginChange();
        input.Selection.Text = "撤销后不应写入";
        input.EndChange();
        Check(input.CanUndo, "Text edit is undoable");
        input.Undo();
        Invoke(win, "CommitMaterial");
        Check(original.SequenceEqual(File.ReadAllBytes(plain.FilePath)), "Undo to original does not rewrite the file");
        Invoke(win, "OpenNoteEditor", plain);
        input = Field<RichTextBox>(win, "editingNoteRichBox");
        RenderSnapshot(rootSurface, 800, 540, null);
        var sync = CheckMaterialSync(win);
        input.AppendText("\r\n已验证图片识别、待办筛选和周报导出。");
        Check(sync.IsChecked == true && sync.Visibility == Visibility.Visible, "Note edit preserves default sync");
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-sync.png"));
        sync.IsChecked = false;
        input.AppendText("\r\n下周继续跟进试用反馈。");
        Check(sync.IsChecked == false, "Typing preserves explicit sync opt-out");
        RenderSnapshot(rootSurface, 660, 460, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-edit-text.png"));
        Invoke(win, "CommitMaterial");
        Check(original.SequenceEqual(File.ReadAllBytes(plain.FilePath)) && Materials(win).EffectiveNoteText(plain).Contains("继续跟进"), "Draft leaves source untouched");
        Invoke(win, "OpenNoteEditor", plain);
        RenderSnapshot(rootSurface, 660, 460, null);
        CheckMaterialSync(win);
        Field<RichTextBox>(win, "editingNoteRichBox").AppendText("完整保存");
        Invoke(win, "CommitMaterial");
        Check(!Materials(win).HasNoteOverride(plain) && workspace.Repository.ReadPreview(plain.FilePath).Contains("完整保存"), "Default updates the source only on save");
        Invoke(win, "OpenNoteEditor", plain);
        Field<RichTextBox>(win, "editingNoteRichBox").AppendText("不应覆盖");
        workspace.Repository.Save(plain.FilePath, new FlowDocument(new Paragraph(new Run("新原文"))), "新原文", Storage.Metadata(plain.FilePath));
        Invoke(win, "CommitMaterial");
        Check(Field<Border>(win, "materialOverlay").Visibility == Visibility.Visible &&
            workspace.Repository.ReadPreview(plain.FilePath).Trim() == "新原文", "Concurrent save blocks overwrite");
        Field<CheckBox>(win, "materialSync").IsChecked = false;
        Invoke(win, "CommitMaterial");
        Check(Materials(win).EffectiveNoteText(plain).Contains("不应覆盖"), "Conflict keeps draft for summary only");
        Invoke(win, "OpenNoteEditor", plain);
        Field<RichTextBox>(win, "editingNoteRichBox").AppendText("再修改");
        Invoke(win, "CommitMaterial");
        Check(Field<Border>(win, "materialOverlay").Visibility == Visibility.Visible, "Reopening a stale draft retains source revision");
        Invoke(win, "CloseMaterial");
        Materials(win).ClearNoteOverride(plain);
        Console.WriteLine("PASS modal source viewer, explicit opt-out and stale revision handling");

        // Result page (reading view with multi-section output + dark theme check)
        var weeklyJob = session.Jobs[SummaryDimensions.Weekly];
        weeklyJob.StartIso = DateTime.Today.AddDays(-6).ToString("yyyy-MM-dd");
        weeklyJob.EndIso = DateTime.Today.ToString("yyyy-MM-dd");
        weeklyJob.TemplateName = "标准周报";
        weeklyJob.Running = false;
        weeklyJob.Dirty = true;
        weeklyJob.UserEdited = false;
        weeklyJob.SavedId = null;
        weeklyJob.Result = "【本周完成】\n"
            + "1. 完成工作总结 11 项界面与交互优化，统一三级字号与隐藏滚动条底边渐隐提示。\n"
            + "2. 结果页默认切换为结构化阅读视图，支持一键进入编辑模式与收纳次要操作。\n"
            + "3. 模板详情操作上移至卡片标题栏，移除历史列表页多余底栏并清洗摘要标题前缀。\n\n"
            + "【进行中】\n"
            + "• 上海测试环境联调 Agnes 3.0 Flash 多模态图片识别，等待桌面端实机回归确认。\n"
            + "• 核对自定义时间跨度（1 天日报 / 2–7 天周报 / 8–31 天月报）扣次边界与错误提示。\n\n"
            + "【下周计划】\n"
            + "1. 根据测试环境反馈收尾细节问题并补齐剩余边界用例。\n"
            + "2. 完成灰度验证清单，确认无误后推进正式发布流程。\n\n"
            + "【备注】\n"
            + "本周待办按已完成、进行中、已逾期区分汇总。";
        typeof(WorkSummaryWindow).GetField("dimension", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(win, SummaryDimensions.Weekly);
        typeof(WorkSummaryWindow).GetField("resultEditing", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(win, false);
        pageField.SetValue(win, "result");
        renderAll.Invoke(win, null);
        var resultFooter = (StackPanel)typeof(WorkSummaryWindow).GetField("footerRight", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(win);
        Action<bool> checkResultActions = canSave =>
        {
            var buttons = resultFooter.Children.Cast<Button>().ToArray();
            Check(buttons.Select(b => AutomationProperties.GetName(b)).SequenceEqual(new[] { "导出", "复制", "保存" }),
                  "Only export, copy and save appear in the result footer, in that order");
            Check(buttons[0].IsEnabled && buttons[1].IsEnabled && buttons[2].IsEnabled == canSave,
                  "Export and copy stay available, save follows changes to the result");
        };
        checkResultActions(true);
        string previousText = weeklyJob.Result;
        weeklyJob.Result = new string('字', 59999) + char.ConvertFromUtf32(0x1f600);
        Invoke(win, "RenderFooter");
        checkResultActions(true);
        weeklyJob.Result += " ";
        Invoke(win, "RenderFooter");
        checkResultActions(false);
        weeklyJob.Result = previousText;
        Invoke(win, "RenderFooter");
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-result.png"));

        // History footer collapsed check
        navMethod.Invoke(win, new object[] { "history" });
        var footerBorderField = typeof(WorkSummaryWindow).GetField("footerBorder", BindingFlags.Instance | BindingFlags.NonPublic);
        var fb = (Border)footerBorderField.GetValue(win);
        Check(fb.Visibility == Visibility.Collapsed, "History page hides empty footer bar");

        // Saved-for-period header indicator screenshot (matching current weekly range)
        weeklyJob.Dirty = false;
        navMethod.Invoke(win, new object[] { SummaryDimensions.Weekly });
        var wRange = WorkSummaryRanges.ForDimension(SummaryDimensions.Weekly, 0, DateTime.Today, DateTime.Today);
        var savedCur = new SavedWorkSummary
        {
            Id = "44444444-4444-4444-4444-444444444444",
            Dimension = SummaryDimensions.Weekly,
            TemplateName = "标准周报",
            StartDate = WorkSummaryRanges.FormatIso(wRange.Item1),
            EndDate = WorkSummaryRanges.FormatIso(wRange.Item2),
            SavedAtUtc = DateTime.UtcNow,
            Content = "【本周完成】\n1. 已保存状态预览"
        };
        session.Store.ApplyUpsertedRecord(savedCur);
        renderAll.Invoke(win, null);
        RenderSnapshot(rootSurface, 800, 540, string.IsNullOrEmpty(renderDir) ? null : Path.Combine(renderDir, "wpf-summary-saved-header.png"));
        // A different summary for this period must not add a second save/overwrite action.
        weeklyJob.StartIso = savedCur.StartDate;
        weeklyJob.EndIso = savedCur.EndDate;
        weeklyJob.Dirty = true;
        pageField.SetValue(win, "result");
        renderAll.Invoke(win, null);
        checkResultActions(true);
        weeklyJob.SavedId = savedCur.Id;
        weeklyJob.Dirty = false;
        renderAll.Invoke(win, null);
        checkResultActions(false);
        weeklyJob.Result += "（修改）";
        weeklyJob.Dirty = true;
        weeklyJob.UserEdited = true;
        renderAll.Invoke(win, null);
        checkResultActions(true);
        Console.WriteLine("PASS work summary footer actions for new, same-period, saved and edited reports");
        weeklyJob.Dirty = false;
        weeklyJob.UserEdited = false;
        weeklyJob.SavedId = null;
        Invoke(win, "OpenHistoryDetail", savedCur);
        var historyFrame = (Border)Field<Border>(win, "contentFill").Child;
        var historyText = Visuals<TextBox>(historyFrame).FirstOrDefault();
        Check(historyText != null, "History editor found");
        historyText.AppendText("未保存草稿");
        Invoke(win, "NavigateBack");
        Invoke(win, "OpenHistoryDetail", savedCur);
        Check(Field<string>(win, "historyEditContent").Contains("未保存草稿") && Field<bool>(win,"historyDirty"), "Back preserves history edits");
        session.Store.ApplyDeletedRecord(savedCur.Id);

        // Dirty open note + open WorkSummaryWindow on "gen" page + save must never re-enter SaveCurrentNoteSafe
        navMethod.Invoke(win, new object[] { SummaryDimensions.Weekly });
        Check((string)pageField.GetValue(win) == "gen", "Returned to gen page before re-entrancy test");
        var openNote = new NoteWindow();
        openNote.Connect(workspace, null, "递归保存回归测试正文");
        var windows = (List<NoteWindow>)typeof(NoteWorkspace).GetField("windows", flags).GetValue(workspace);
        windows.Add(openNote);
        var dirtyField = typeof(NoteWindow).GetField("dirty", BindingFlags.Instance | BindingFlags.NonPublic);
        dirtyField.SetValue(openNote, true);
        int notifyCount = 0;
        Action onNotify = () => notifyCount++;
        Storage.NotesChanged += onNotify;
        try
        {
            Check(openNote.SaveCurrentNoteSafe(), "SaveCurrentNoteSafe succeeds with WorkSummaryWindow open");
            var frame = new System.Windows.Threading.DispatcherFrame();
            var pump = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            pump.Tick += (s, e) => { pump.Stop(); frame.Continue = false; };
            pump.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Check(notifyCount == 1, "SaveCurrentNoteSafe with WorkSummaryWindow open must notify once, got " + notifyCount);
            Check(!(bool)dirtyField.GetValue(openNote), "Note dirty flag cleared after save");
            var source = new SummarySourceNote { FilePath = openNote.FilePath, OriginalText = "递归保存回归测试正文" };
            Invoke(win, "OpenNoteEditor", source);
            Field<RichTextBox>(win,"editingNoteRichBox").AppendText("素材编辑");
            openNote.Editor.AppendText("刚刚输入的新内容");
            Check((bool)dirtyField.GetValue(openNote), "Source has pending edits");
            Invoke(win, "CommitMaterial");
            Check((bool)dirtyField.GetValue(openNote) && NoteDocumentRtf.PreviewText(openNote.Editor.Document).Contains("刚刚输入") &&
                !workspace.Repository.ReadPreview(openNote.FilePath).Contains("素材编辑"), "Summary cannot clobber a dirty open note");
            Invoke(win,"CloseMaterial");
        }
        finally
        {
            Storage.NotesChanged -= onNotify;
            windows.Remove(openNote);
            openNote.DiscardAndClose();
        }
        Console.WriteLine("PASS no recursive save loop when WorkSummaryWindow receives NotesChanged");

        // Verify ResetUserScopedState clears drafts, saved IDs, and note/todo overrides on account switch
        session.Jobs[SummaryDimensions.Daily].Result = "User A draft";
        session.Jobs[SummaryDimensions.Daily].SavedId = "99999999-9999-9999-9999-999999999999";
        Materials(win).NoteOverrides["k1"] = new NoteOverrideEntry { Text = "override" };
        Materials(win).SetTodoOverride(sampleTodo, "override", true);
        Invoke(win, "ToggleSupplement");
        Field<TextBox>(win, "liveSupBox").Text = "仅账号A";
        Invoke(win, "OpenNoteEditor", plain);
        typeof(WorkSummarySession).GetMethod("ResetUserScopedState", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(session, null);
        Invoke(win, "OnSessionStateChanged");
        Check(Materials(win).Supplement == "" && Field<Border>(win, "supplementHost").Child == null &&
            Field<Border>(win, "materialOverlay").Visibility == Visibility.Collapsed &&
              session.HistoryEdits.Count == 0, "User change discards account-scoped form state");
        Check(string.IsNullOrEmpty(session.Jobs[SummaryDimensions.Daily].Result) &&
              string.IsNullOrEmpty(session.Jobs[SummaryDimensions.Daily].SavedId) &&
              Materials(win).IsEmpty,
              "ResetUserScopedState clears all in-memory drafts and overrides");
        Invoke(win, "NavigateSidebar", SummaryDimensions.Daily);
        Check(Materials(win).IsEmpty, "Switching users clears inactive ranges as well");

        // Private sessions cannot open saved note files. Exercise the shared header on an in-memory todo.
        var previousPrivacy = InitConfig.GetConfigValue("checkBox3");
        try
        {
            InitConfig.SetConfigValue("checkBox3", "True");
            session.NotifyPrivacyOrStorageChanged();
            var privateTodo = new SummarySourceTodo { Id = 123, Text = "无痕待办", Created = DateTime.Now };
            Invoke(win, "OpenTodoEditor", privateTodo);
            RenderSnapshot(rootSurface, 660, 460, null);
            var privateSync = CheckMaterialSync(win, true);
            Visuals<TextBox>(overlay).Single().Text = "仅本次总结";
            Check(!privateSync.IsEnabled && privateSync.IsChecked == false && privateSync.Visibility == Visibility.Visible,
                "Private edits never enable source writes");
            Invoke(win, "CommitMaterial");
            Check(Materials(win).EffectiveTodoText(privateTodo) == "仅本次总结" && privateTodo.Text == "无痕待办",
                "Incognito edits stay in the summary");
        }
        finally
        {
            InitConfig.SetConfigValue("checkBox3", previousPrivacy);
        }

        session.NotifyPrivacyOrStorageChanged();
        Check(Materials(win).IsEmpty, "Switching back to normal storage drops incognito edits");
        Invoke(win, "NavigateSidebar", SummaryDimensions.Weekly);
        Materials(win).SetTodoOverride(sampleTodo, "关闭后不可见", false);
        win.Close();
        var reopened = new WorkSummaryWindow(session);
        Check(Materials(reopened).IsEmpty, "Reopening the window does not reuse temporary material edits");
        reopened.Close();
        session.Dispose();
        Console.WriteLine("PASS WorkSummaryWindow layout, sub-pages, popovers, and live sticky-note theme following");
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject parent) where T : DependencyObject
    {
        if (parent is T) yield return (T)parent;
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
            foreach (var child in Visuals<T>(VisualTreeHelper.GetChild(parent, i))) yield return child;
    }

    private static void VerifyIncrementalRefresh(NoteWorkspace workspace)
    {
        var repo = workspace.Repository;
        string path = repo.NewPath();
        Action<string> write = text => repo.Save(path, new FlowDocument(new Paragraph(new Run(text))),
            text, new NoteMetadata { ThemeId = 15 });
        write("initial");
        var item = TodoStore.AddDetailed("增量待办", null, RepeatRule.None, TodoPriority.Normal, false);
        using (var session = new WorkSummarySession(workspace, null, null))
        {
            var win = new WorkSummaryWindow(session);
            Func<SummaryCollectedScope> scope = () => Field<SummaryCollectedScope>(win, "currentScope");
            Func<SummarySourceTodo> todo = () => scope().ExtraTodos.Single(t => t.Id == item.Id);
            Func<SummarySourceNote> note = () => scope().Notes.Single(n => n.Key == path);
            var notes = scope().Notes;
            var stable = notes.First(n => n.ImageCount > 0);
            var rows = Field<ScrollViewer>(win, "contentScroll").Content;
            var selectedNotes = Field<HashSet<string>>(win, "checkedNotes");
            var selectedTodos = Field<HashSet<int>>(win, "checkedTodos");
            selectedNotes.Remove(stable.Key);
            selectedTodos.Add(item.Id);
            var stamp = File.GetLastWriteTimeUtc(path);
            Invoke(win, "OpenNoteEditor", note());
            var editor = Field<RichTextBox>(win, "editingNoteRichBox");
            editor.AppendText("尚未保存");

            // An accidental rescan would lose both a locked note and a file moved out of range.
            File.SetLastWriteTime(path, DateTime.Today.AddMonths(-2));
            using (File.Open(stable.Key, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                TodoStore.SetText(item, "待办单独更新");
                PumpUntil(() => todo().Text == item.Text);
                Check(scope().Notes == notes && scope().Notes.Contains(stable) && note().OriginalText == "initial" &&
                    rows == Field<ScrollViewer>(win, "contentScroll").Content,
                    "A todo notification neither rescans notes nor rebuilds visible note previews");
                Check(editor == Field<RichTextBox>(win, "editingNoteRichBox") &&
                    NoteDocumentRtf.PreviewText(editor.Document).Contains("尚未保存"),
                    "An open editor keeps its unsaved text during refresh");
                Invoke(win, "CloseMaterial");
                Invoke(win, "OpenTodoEditor", todo());
                Visuals<TextBox>(Field<Border>(win, "materialOverlay")).Single().Text = "弹窗同步待办";
                Invoke(win, "CommitMaterial");
                Check(todo().Text == "弹窗同步待办" && scope().Notes == notes &&
                    rows == Field<ScrollViewer>(win, "contentScroll").Content && !Field<DispatcherTimer>(win, "externalReloadTimer").IsEnabled,
                    "Syncing a task consumes its notification without a second scan or note row rebuild");
            }
            write("new content A");
            File.SetLastWriteTimeUtc(path, stamp);
            TodoStore.SetText(item, "同批变更");
            PumpUntil(() => !Field<DispatcherTimer>(win, "externalReloadTimer").IsEnabled);
            Check(note().OriginalText == "new content A" && todo().Text == "同批变更" && scope().Notes.Contains(stable) &&
                !selectedNotes.Contains(stable.Key) && selectedNotes.Contains(path) && selectedTodos.Contains(item.Id),
                "Mixed notifications refresh both, use length even at equal mtime and preserve selection and unchanged notes");

            // Generation must bypass the incremental shortcut even for a same-size replacement.
            var bytes = File.ReadAllBytes(path);
            var latin = System.Text.Encoding.GetEncoding(28591);
            File.WriteAllBytes(path, latin.GetBytes(latin.GetString(bytes).Replace("new content A", "new content B")));
            File.SetLastWriteTimeUtc(path, stamp);
            Invoke(win, "ReloadScope", false);
            Check(note().OriginalText == "new content B", "Pre-generation reload checks the file, not just its metadata");
            var tasks = scope().ExtraTodos;
            File.SetLastWriteTime(path, DateTime.Today.AddMonths(-2));
            Storage.NotifyNotesChanged();
            PumpUntil(() => !selectedNotes.Contains(path));
            Check(scope().ExtraTodos == tasks && selectedTodos.Contains(item.Id),
                "A notes-only refresh trims missing notes without remapping tasks");
            win.Close();
        }
        Console.WriteLine("PASS separate and coalesced source refreshes, open editor, unchanged notes and pre-generation freshness");
    }

    private sealed class FakeSummaryServer : HttpMessageHandler
    {
        internal int Posts, Queries, Cancels, Searches, Details;
        internal string Id, UserId;
        internal bool SentTodo, SentExtra;
        internal JObject LastSubmission;
        internal readonly string[] RecordIds = Enumerable.Range(0, 61).Select(i => Guid.NewGuid().ToString()).ToArray();
        internal bool LoseResponse, Refunded, Failed;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string path = request.RequestUri.AbsolutePath;
            if (path.EndsWith("/quota")) return Json(new { quota = new { bonus = 1 }, jobRecovery = true, generationAvailable = true });
            if (path.EndsWith("/library/index"))
                return Json(new { customTemplates = new object[0], histories = RecordIds.Select((id,i) =>
                    new { id, userId = UserId, savedAtUtc = DateTime.UtcNow.AddMinutes(-i), previewOnly = true, content = "开头" }) });
            if (path.EndsWith("/records/search"))
            {
                Searches++;
                string q = JObject.Parse(await request.Content.ReadAsStringAsync()).Value<string>("query");
                return Json(new { ids = q == "结尾" ? new[] { RecordIds.Last() } : new string[0] });
            }
            if (path.EndsWith("/records/" + RecordIds.Last()))
            {
                Details++;
                return Json(new { record = new { id = RecordIds.Last(), userId = UserId, content = "开头及结尾" } });
            }
            string status;
            if (request.Method == HttpMethod.Post)
            {
                Posts++;
                var body = JObject.Parse(await request.Content.ReadAsStringAsync());
                LastSubmission = body;
                Id = body.Value<string>("requestId");
                var todo = ((JArray)body["todos"]).OfType<JObject>().FirstOrDefault();
                SentTodo = todo != null && todo.Value<string>("text") == "联调";
                SentExtra = todo != null && todo.Properties().Any(p => p.Name != "status" && p.Name != "text" && p.Name != "date");
                if (LoseResponse) throw new TaskCanceledException("simulated post timeout");
                status = "queued";
            }
            else
            {
                if (string.IsNullOrEmpty(Id) || !path.EndsWith("/jobs/" + Id)) throw new Exception("wrong recovery key");
                if (request.Method == HttpMethod.Delete) { Cancels++; status = "canceled"; }
                else { Queries++; status = Failed ? "failed" : "succeeded"; }
            }
            return Json(new { job = new { id = Id, dimension = "weekly", status = status, result = "生成成功", refunded = Refunded } });
        }

        private static HttpResponseMessage Json(object body)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JObject.FromObject(body).ToString()) };
        }
    }

    private static void PumpUntil(Func<bool> condition)
    {
        var frame = new DispatcherFrame();
        var end = DateTime.UtcNow.AddSeconds(10);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (s,e) => { if (condition() || DateTime.UtcNow >= end) frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        Check(condition(), "Async operation timed out");
    }

    private static void VerifyRecovery(NoteWorkspace workspace)
    {
        var fake = new FakeSummaryServer();
        using (var cloud = new CloudSync(new CloudApi(fake), false))
        {
            string uid = Guid.NewGuid().ToString();
            typeof(CloudSync).GetProperty("Session", flags).SetValue(cloud, new CloudSession {
                UserId = uid, Token = new string('a',43), RefreshToken = new string('r',43),
                SessionId = Guid.NewGuid().ToString(), ProtocolVersion = 2,
                ExpiresUtc = DateTime.UtcNow.AddHours(1), RefreshExpiresUtc = DateTime.UtcNow.AddDays(1) });
            string dim = SummaryDimensions.Weekly;
            fake.UserId = uid;
            var first = new WorkSummarySession(workspace, cloud, null);
            var win = new WorkSummaryWindow(first);
            PumpUntil(() => first.LibraryLoaded && first.QuotaReady);
            Invoke(win, "NavigateSidebar", "history");
            Check(Field<int>(win, "nextHistoryRow") == 30 && fake.Details == 0, "Only the first page creates history cards");
            Invoke(win, "AppendHistoryPage");
            Invoke(win, "AppendHistoryPage");
            Check(Field<int>(win, "nextHistoryRow") == 61, "Last page is reachable");
            var search = Field<TextBox>(win,"historySearchInput");
            search.Text = "结";
            search.Text = "结尾";
            PumpUntil(() => Field<int>(win,"nextHistoryRow") == 1);
            var match = Field<List<SavedWorkSummary>>(win, "historyItems").Single();
            Check(fake.Searches == 1 && match.Id == fake.RecordIds.Last(), "One debounced query finds text outside preview");
            Invoke(win,"OpenHistoryDetail",match);
            PumpUntil(() => Field<string>(win,"page") == "hdetail");
            Check(fake.Details == 1 && Field<string>(win,"historyEditContent") == "开头及结尾", "Detail loads untruncated content on demand");
            Check(Field<StackPanel>(win, "historyRows") == null && Field<StackPanel>(win, "historyListContainer") == null &&
                Field<TextBox>(win, "historySearchInput") == null && Field<List<SavedWorkSummary>>(win, "historyItems") == null,
                "The detail page releases the hidden history list and search controls");
            Invoke(win, "NavigateBack");
            PumpUntil(() => Field<int>(win, "nextHistoryRow") == 1);
            Check(Field<TextBox>(win, "historySearchInput").Text == "结尾" &&
                Field<List<SavedWorkSummary>>(win, "historyItems").Single().Id == match.Id,
                "Returning to history restores the query and its matching record");
            win.Close();
            Console.WriteLine("PASS lazy history cards, full text lookup, and on-demand detail");
            var quota = first.RefreshQuotaAsync();
            PumpUntil(() => quota.IsCompleted);
            Check(first.GenerationAvailable && first.SupportsRecovery,"Recovery capability detected");
            Action<WorkSummarySession> submit = s => s.StartGeneration(
                new SummaryMaterials(dim,DateTime.Today.AddDays(-6),DateTime.Today) { Supplement = "仅内存使用的补充说明" },
                s.GetActiveTemplate(dim), new SummarySourceNote[0],new[] {new SummarySourceTodo { Id = 711, Text = "联调" }});
            fake.LoseResponse = true;
            submit(first);
            PumpUntil(() => fake.Posts == 1);
            Check(fake.SentTodo && !fake.SentExtra, "Model receives only task body, status, and date");
            string file = first.Jobs[dim].Pending.FileName;
            Check(File.Exists(file) && !File.ReadAllText(file).Contains("仅内存使用"),"Recovery metadata contains no source prompt");
            first.Dispose();
            using (var second = new WorkSummarySession(workspace, cloud, null))
            {
                var job = second.Jobs[dim];
                var refresh = second.RefreshQuotaAsync();
                PumpUntil(() => refresh.IsCompleted && !job.Running);
                Check(fake.Posts == 1 && fake.Queries == 1 && job.Result == "生成成功","Lost create response and restart recover without repost");
                string receipt = job.ResultTicket;
                Check(receipt != file && File.Exists(receipt) && !File.Exists(file), "Successful job keeps a distinct recovery key");
                var previous = "保留原稿";
                job.StartIso = "2026-01-01";
                job.Result = previous;
                job.SavedId = "saved";
                fake.LoseResponse = false;
                string last = null;
                second.NotificationRaised += (d,msg,err) => last = msg;
                foreach (bool refund in new[] { false, true })
                {
                    last = null;
                    fake.Refunded = refund;
                    int posts = fake.Posts;
                    submit(second);
                    PumpUntil(() => fake.Posts == posts + 1);
                    second.CancelGeneration(dim);
                    PumpUntil(() => !job.Running);
                    Check(last != null && last.Contains(refund ? "已退回" : "未退回") && !File.Exists(file), "Refund follows server confirmation");
                }
                Check(fake.Cancels == 2 && File.Exists(receipt), "Cancel does not remove the previous recovery key");
                var editor = new WorkSummaryWindow(second);
                var weekly = Materials(editor);
                var todo = new SummarySourceTodo { Id = 42, Text = "原待办" };
                var note = new SummarySourceNote { FilePath = "test", OriginalText = "原文", UpdatedAt = DateTime.Today };
                weekly.SetTodoOverride(todo, "周报待办", true);
                weekly.NoteOverrides[note.Key] = new NoteOverrideEntry { Text = "周报便签" };
                weekly.Supplement = "周报补充";
                Action submitWeekly = () => second.StartGeneration(weekly, second.GetActiveTemplate(dim), new[] { note }, new[] { todo });
                fake.Failed = true;
                submitWeekly();
                PumpUntil(() => !job.Running);
                Check(job.StartIso == "2026-01-01" && job.Result == previous && job.SavedId == "saved", "Failed generation keeps previous result metadata");
                Check(File.Exists(receipt), "A failed replacement retains the previous lookup past restart");
                Check(Materials(editor).HasNoteOverride(note), "A failed submission retains materials for retry");
                fake.Failed = false;
                submitWeekly();
                Invoke(editor, "NavigateSidebar", SummaryDimensions.Daily);
                Materials(editor).SetTodoOverride(todo, "日报待办", false);
                PumpUntil(() => !job.Running);
                var sent = fake.LastSubmission;
                Check((string)sent["notes"][0]["text"] == "周报便签" && (string)sent["todos"][0]["text"] == "周报待办" &&
                    (string)sent["todos"][0]["status"] == "done" && (string)sent["supplement"] == "周报补充",
                    "Switching reports during submission preserves the original text, completion and supplement");
                Check(Materials(editor).EffectiveTodoText(todo) == "日报待办", "Weekly completion preserves daily edits");
                Invoke(editor, "NavigateSidebar", dim);
                Check(Materials(editor).IsEmpty, "Successful generation releases only submitted materials");
                editor.Close();
                SummaryTicket.Clear(receipt);
            }
        }
        Console.WriteLine("PASS transport timeout, restart, cancellation and draft preservation");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string workDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "KimNotes-summary-test-" + Guid.NewGuid().ToString("N"));
        string renderDir = args.Length > 1 ? args[1] : null;
        Directory.CreateDirectory(workDir);
        Environment.SetEnvironmentVariable("KIMNOTES_DATA_DIR", workDir);

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // The offscreen host does not enter Application.Run like the shipping app.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
        InitConfig.InitSettings();
        DesktopCardTheme.Ensure();

        var workspace = new NoteWorkspace();
        VerifyTextLimits();
        VerifyCustomSpanRules();
        VerifyStoreIsolationAndTemplates(workspace.Repository);
        VerifyTextPreview();
        VerifyMultimodalCollectorAndSourceSync(workspace);
        VerifyMaterialTabs(workspace, renderDir);
        VerifyWindowAndThemeFollowing(workspace, renderDir);
        VerifyIncrementalRefresh(workspace);
        VerifyRecovery(workspace);

        app.Shutdown();
        return 0;
    }
}
