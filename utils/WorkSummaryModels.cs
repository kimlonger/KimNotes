using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace KimNotes.utils
{
    internal static class SummaryDimensions
    {
        internal const string Daily = "daily";
        internal const string Weekly = "weekly";
        internal const string Monthly = "monthly";
        internal const string Custom = "custom";
        internal const int MaxCustomSpanDays = 31;

        internal static readonly string[] All = { Daily, Weekly, Monthly, Custom };

        internal static string Label(string dim)
        {
            switch (dim)
            {
                case Daily: return "日报";
                case Weekly: return "周报";
                case Monthly: return "月报";
                case Custom: return "自定义";
                default: return "工作总结";
            }
        }

        internal static string StageLabel(string dim) => dim == Custom ? "阶段" : Label(dim);

        internal static string ResetActionLabel(string dim)
        {
            switch (dim)
            {
                case Daily: return "回到今天";
                case Weekly: return "回到本周";
                case Monthly: return "回到本月";
                default: return "重置";
            }
        }

        internal static int CycleDays(string pool)
        {
            switch (pool)
            {
                case Daily: return 1;
                case Weekly: return 6;
                case Monthly: return 25;
                default: return 6;
            }
        }
    }

    internal static class SummaryText
    {
        internal const int MaxMaterials = 20000;
        internal const int MaxTodo = 500;
        internal const int MaxRecord = 60000;
        internal const int MaxSearch = 256;
        internal const int MaxSections = 12;

        // Match Go's utf8.RuneCountInString. WPF MaxLength counts UTF-16 units.
        internal static int Count(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int count = text.Length;
            for (int i = 0; i < text.Length - 1; i++)
            {
                if (!char.IsSurrogatePair(text[i], text[i + 1])) continue;
                count--;
                i++;
            }
            return count;
        }

        // Materials and template fields are trimmed before validation. Saved records are counted as sent.
        internal static int CountTrimmed(string text) => Count(text?.Trim());

        internal static string LimitMessage(string field, int count, int limit) =>
            count > limit ? $"{field}最多 {limit:N0} 字，已超出 {count - limit:N0} 字" : null;

        internal static string TemplateLimit(SummaryTemplate draft)
        {
            if (draft == null) return null;
            var reason = LimitMessage("模板名称", CountTrimmed(draft.Name), 32);
            if (reason != null) return reason;
            if (draft.Sections.Count > MaxSections) return $"最多添加 {MaxSections} 个模块";
            for (int i = 0; i < draft.Sections.Count; i++)
            {
                var section = draft.Sections[i];
                if (string.IsNullOrWhiteSpace(section.Heading)) continue;
                reason = LimitMessage($"模块 {i + 1} 名称", CountTrimmed(section.Heading), 24)
                    ?? LimitMessage($"模块 {i + 1} 写作要求", CountTrimmed(section.Tip), 120);
                if (reason != null) return reason;
            }
            return null;
        }
    }

    internal static class SummaryFormats
    {
        internal const string Numbered = "num";
        internal const string Bullet = "bullet";
        internal const string Paragraph = "para";
        internal static readonly string[] All = { Numbered, Bullet, Paragraph };

        internal static string Label(string format)
        {
            switch (format)
            {
                case Bullet: return "要点";
                case Paragraph: return "段落";
                default: return "编号";
            }
        }
    }

    internal sealed class SummaryTemplateSection
    {
        [JsonProperty("heading")]
        public string Heading { get; set; } = "";

        [JsonProperty("format")]
        public string Format { get; set; } = SummaryFormats.Numbered;

        [JsonProperty("tip")]
        public string Tip { get; set; } = "";

        [JsonProperty("examples")]
        public List<string> Examples { get; set; } = new List<string>();

        internal SummaryTemplateSection Clone() => new SummaryTemplateSection
        {
            Heading = Heading ?? "",
            Format = string.IsNullOrEmpty(Format) ? SummaryFormats.Numbered : Format,
            Tip = Tip ?? "",
            Examples = Examples != null ? new List<string>(Examples) : new List<string>()
        };
    }

    internal sealed class SummaryTemplate
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("dimension")]
        public string Dimension { get; set; } = SummaryDimensions.Weekly;

        [JsonProperty("name")]
        public string Name { get; set; } = "";

        [JsonIgnore]
        public bool IsBuiltIn { get; set; }

        [JsonProperty("sections")]
        public List<SummaryTemplateSection> Sections { get; set; } = new List<SummaryTemplateSection>();

        internal SummaryTemplate Clone() => new SummaryTemplate
        {
            Id = Id,
            Dimension = Dimension,
            Name = Name ?? "",
            IsBuiltIn = IsBuiltIn,
            Sections = Sections != null ? Sections.Select(s => s.Clone()).ToList() : new List<SummaryTemplateSection>()
        };
    }

    internal sealed class SavedWorkSummary
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("userId", NullValueHandling = NullValueHandling.Ignore)]
        public string UserId { get; set; }

        [JsonProperty("dimension")]
        public string Dimension { get; set; }

        [JsonProperty("templateName")]
        public string TemplateName { get; set; }

        [JsonProperty("startDate")]
        public string StartDate { get; set; }

        [JsonProperty("endDate")]
        public string EndDate { get; set; }

        [JsonProperty("savedAtUtc")]
        public DateTime SavedAtUtc { get; set; }

        [JsonProperty("previewOnly", DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool PreviewOnly { get; set; }

        [JsonProperty("content")]
        public string Content { get; set; } = "";

        [JsonIgnore]
        internal string SavedAtDisplay => SavedAtUtc.ToLocalTime().ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);
    }

    internal sealed class SummaryQuotaPool
    {
        public int Available { get; set; } = 1;
        public int CycleDays { get; set; } = 1;
        public string ResetOn { get; set; }

        internal string ShortResetDate
        {
            get
            {
                if (string.IsNullOrEmpty(ResetOn) || ResetOn.Length < 10) return ResetOn ?? "";
                return ResetOn.Substring(5).Replace('-', '/');
            }
        }
    }

    internal sealed class SummaryQuotaSnapshot
    {
        public bool GenerationAvailable { get; set; } = true;
        public bool JobRecovery { get; set; }
        public string Today { get; set; } = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        public SummaryQuotaPool Daily { get; set; } = new SummaryQuotaPool { Available = 1, CycleDays = 1 };
        public SummaryQuotaPool Weekly { get; set; } = new SummaryQuotaPool { Available = 1, CycleDays = 6 };
        public SummaryQuotaPool Monthly { get; set; } = new SummaryQuotaPool { Available = 1, CycleDays = 25 };
        public int Bonus { get; set; }

        internal SummaryQuotaPool Pool(string pool)
        {
            switch (pool)
            {
                case SummaryDimensions.Daily: return Daily;
                case SummaryDimensions.Weekly: return Weekly;
                default: return Monthly;
            }
        }
    }

    internal sealed class SummaryQuotaResolution
    {
        public string CostPool { get; set; }
        public int SpanDays { get; set; }
        public bool OverSpan { get; set; }
        public int PeriodicAvailable { get; set; }
        public string ResetOn { get; set; }
        public int BonusAvailable { get; set; }
        public bool CanGenerate => !OverSpan && (PeriodicAvailable > 0 || BonusAvailable > 0);

        internal string ShortResetDate =>
            !string.IsNullOrEmpty(ResetOn) && ResetOn.Length >= 10 ? ResetOn.Substring(5).Replace('-', '/') : (ResetOn ?? "");
    }

    internal sealed class SummaryJobState
    {
        public string Id { get; set; }
        public string Dimension { get; set; }
        public string Status { get; set; }
        public string Result { get; set; }
        public string ErrorCode { get; set; }
        public string ErrorMessage { get; set; }
        public string CostPool { get; set; }
        public string CostType { get; set; }
        public bool Refunded { get; set; }
    }

    internal static class WorkSummaryRanges
    {
        internal static DateTime LatestCustomEnd(DateTime start)
        {
            // The start date counts as day one, including across month and year boundaries.
            int offset = Math.Min(SummaryDimensions.MaxCustomSpanDays - 1, (DateTime.MaxValue - start.Date).Days);
            return start.Date.AddDays(offset);
        }

        internal static (DateTime Start, DateTime End) ForDimension(string dimension, int offset, DateTime customStart, DateTime customEnd, DateTime? todayOverride = null)
        {
            var today = (todayOverride ?? DateTime.Today).Date;
            if (dimension == SummaryDimensions.Custom)
            {
                var a = customStart.Date;
                var b = customEnd.Date;
                return a <= b ? (a, b) : (b, a);
            }
            if (dimension == SummaryDimensions.Daily)
            {
                var d = today.AddDays(offset);
                return (d, d);
            }
            if (dimension == SummaryDimensions.Weekly)
            {
                int dow = today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek;
                var monday = today.AddDays(-(dow - 1) + offset * 7);
                return (monday, monday.AddDays(6));
            }
            var monthBase = new DateTime(today.Year, today.Month, 1).AddMonths(offset);
            var monthEnd = monthBase.AddMonths(1).AddDays(-1);
            return (monthBase, monthEnd);
        }

        internal static string FormatIso(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        internal static string FormatRangeLabel(DateTime start, DateTime end) =>
            start.Date == end.Date
                ? start.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)
                : $"{start:MM/dd} – {end:MM/dd}";

        internal static SummaryQuotaResolution ResolveQuota(string dimension, DateTime start, DateTime end, SummaryQuotaSnapshot snapshot)
        {
            var q = snapshot ?? new SummaryQuotaSnapshot();
            int days = Math.Max(1, (end.Date - start.Date).Days + 1);
            if (dimension == SummaryDimensions.Custom && days > SummaryDimensions.MaxCustomSpanDays)
            {
                return new SummaryQuotaResolution
                {
                    SpanDays = days,
                    OverSpan = true,
                    BonusAvailable = q.Bonus
                };
            }
            // Custom date range rule: 1 day -> daily, 2-7 days -> weekly, 8-31 days (>7 days) -> monthly.
            string pool = dimension != SummaryDimensions.Custom
                ? dimension
                : (days == 1 ? SummaryDimensions.Daily : days <= 7 ? SummaryDimensions.Weekly : SummaryDimensions.Monthly);
            var p = q.Pool(pool);
            return new SummaryQuotaResolution
            {
                CostPool = pool,
                SpanDays = days,
                OverSpan = false,
                PeriodicAvailable = p.Available,
                ResetOn = p.ResetOn,
                BonusAvailable = q.Bonus
            };
        }
    }

    internal static class WorkSummaryTemplates
    {
        internal static readonly IReadOnlyList<SummaryTemplate> BuiltIn = new[]
        {
            Make("bd1", SummaryDimensions.Daily, "简洁清单",
                Sec("今日完成", SummaryFormats.Numbered, "合并同类碎事，写清事项与结果", "完成下周活动方案初稿并同步业务方确认", "处理 6 条客户咨询，其中 4 条已完成跟进"),
                Sec("待跟进与卡点", SummaryFormats.Bullet, "未闭环事项、阻塞点或待确认项", "合同用印流程待法务复核，预计明天上午完成"),
                Sec("明日计划", SummaryFormats.Numbered, "按优先级列出明日重点 1–3 项", "敲定最终排期并通知各协作方")),
            Make("bd2", SummaryDimensions.Daily, "汇报对齐",
                Sec("关键进展", SummaryFormats.Numbered, "重点事项的进度变化与阶段结果", "季度物料采购比价已完成，已筛选 2 家候选供应商"),
                Sec("风险与卡点", SummaryFormats.Bullet, "可能影响排期的问题及原因", "外包设计排期紧张，初稿可能顺延半天"),
                Sec("需协调支持", SummaryFormats.Bullet, "需谁在何时前协助（有则写明）", "需部门负责人在明天中午前确认最终预算"),
                Sec("明日重点", SummaryFormats.Numbered, "明日优先推进的核心事项", "跟进设计初稿评审并锁定制版时间")),
            Make("bd3", SummaryDimensions.Daily, "结果复盘",
                Sec("关键产出", SummaryFormats.Numbered, "今日交付物与素材中的具体数据", "完成 3 份客户回访纪要，回收有效建议 5 条"),
                Sec("复盘与归因", SummaryFormats.Paragraph, "简析进度波动原因或有效做法", "下午沟通效率偏低，主要因前置需求边界未对齐，会议耗时超出预期。"),
                Sec("优化动作", SummaryFormats.Numbered, "下一步具体改进措施", "后续评审前先发要点清单，提前确认待决策问题")),

            Make("bw1", SummaryDimensions.Weekly, "标准周报",
                Sec("本周完成", SummaryFormats.Numbered, "按事项合并归类，写清交付与结果", "完成 Q4 复盘报告并组织团队评审，确认 3 项下月重点", "跟进完成 12 份合作协议续签与归档"),
                Sec("进行中", SummaryFormats.Bullet, "未完成事项、当前阶段与节点", "新人入职手册修订（初稿已完成，待业务主管校对）"),
                Sec("问题与风险", SummaryFormats.Bullet, "阻塞点、逾期项或需提前同步的风险", "供应商报价尚未齐全，可能影响下周比价会"),
                Sec("下周计划", SummaryFormats.Numbered, "下周优先目标、动作与时间节点", "周一前收齐报价并完成供应商终选")),
            Make("bw2", SummaryDimensions.Weekly, "向上汇报",
                Sec("核心结论", SummaryFormats.Paragraph, "先说本周最重要的结果与整体进度", "本周核心事项均按计划推进，重点项目已完成方案定稿，下周进入执行阶段。"),
                Sec("重点成果", SummaryFormats.Numbered, "精选关键产出，突出业务影响与数据", "优化周度报销初审清单，单批核对耗时缩短约 1 小时"),
                Sec("风险与待决策", SummaryFormats.Bullet, "需拍板事项、资源缺口与潜在延期", "渠道预算调整方案待确认，影响下月投放排期"),
                Sec("下周重点", SummaryFormats.Numbered, "下周核心目标与关键里程碑", "周三前完成方案拍板，周五输出首周执行反馈")),
            Make("bw3", SummaryDimensions.Weekly, "问题复盘",
                Sec("目标达成", SummaryFormats.Bullet, "对照本周目标标注达成或未达成状态", "方案评审：已完成", "数据看板整理：推进中（待补齐 2 个部门数据）"),
                Sec("本周亮点", SummaryFormats.Bullet, "做得好的做法或超预期进展", "提前完成客户沟通准备，一次过审节省返工时间"),
                Sec("卡点复盘", SummaryFormats.Paragraph, "分析未完成或逾期原因与教训", "跨部门取数前未明确口径，导致中途返工核对。"),
                Sec("后续行动", SummaryFormats.Numbered, "具体改进措施与跟进安排", "下周发数前先统一字段说明，避免重复沟通")),

            Make("bm1", SummaryDimensions.Monthly, "月度总结",
                Sec("本月概览", SummaryFormats.Paragraph, "概括本月工作重心与整体完成情况", "本月围绕年终交付与流程规范两条主线推进，关键节点整体按期落地。"),
                Sec("重点工作", SummaryFormats.Numbered, "按主题归类核心工作、结果与数据", "完成 4 场客户交流会筹备与跟进，沉淀意向需求清单"),
                Sec("遗留与风险", SummaryFormats.Bullet, "未闭环事项、逾期任务与持续关注项", "部分跨部门流程文档尚待相关负责人终审"),
                Sec("下月计划", SummaryFormats.Numbered, "下月目标、重点任务与关键节点", "推进制度定稿并完成团队内部宣贯")),
            Make("bm2", SummaryDimensions.Monthly, "复盘沉淀",
                Sec("核心成果", SummaryFormats.Numbered, "本月最有价值的产出与实际影响", "梳理高频问题应答手册，减少重复沟通成本"),
                Sec("经验沉淀", SummaryFormats.Bullet, "可复用的方法、模板或协作经验", "多方协作前先拉群对齐目标与截止时间，返工明显减少"),
                Sec("不足与改进", SummaryFormats.Bullet, "暴露出的短板及对应调整方式", "月度计划拆解偏粗，下月细化到每周检查点"),
                Sec("下月聚焦", SummaryFormats.Paragraph, "明确下月最值得投入的 1–2 个方向", "聚焦重点项目按期交付与文档标准化沉淀。")),
            Make("bm3", SummaryDimensions.Monthly, "绩效述职",
                Sec("核心业绩", SummaryFormats.Numbered, "突出本人主导的成果与可核实数据", "主导年度预算汇总与三轮核对，零错漏按期提交"),
                Sec("协作与贡献", SummaryFormats.Bullet, "跨部门配合与支持落地的事项", "配合销售与财务完成重点客户回款对账"),
                Sec("复盘与成长", SummaryFormats.Bullet, "本月关键收获与能力提升", "提升了跨部门推进与需求拆解效率"),
                Sec("下月目标", SummaryFormats.Numbered, "下月个人重点目标与预期结果", "推动报销流程提速方案试点并收集反馈")),

            Make("bc1", SummaryDimensions.Custom, "阶段汇报",
                Sec("周期概览", SummaryFormats.Paragraph, "概括本阶段背景、重心与推进情况", "本阶段完成前期调研、方案评审与首轮试点准备，整体进展符合预期。"),
                Sec("核心成果", SummaryFormats.Numbered, "阶段内主要交付物与关键进展", "完成 3 个业务场景调研并形成执行方案"),
                Sec("遗留与风险", SummaryFormats.Bullet, "未解决问题、逾期项及影响范围", "部分执行细节仍待业务方进一步确认"),
                Sec("后续安排", SummaryFormats.Numbered, "下一阶段重点任务与推进节奏", "启动试点落地并每周同步阶段结果")),
            Make("bc2", SummaryDimensions.Custom, "项目复盘",
                Sec("背景与目标", SummaryFormats.Paragraph, "简述项目起因、周期与预期目标", "为缩短审批与汇总耗时，启动月度资料线上化试点。"),
                Sec("关键交付", SummaryFormats.Numbered, "按模块或节点列出已落地内容", "完成表单标准、填报指引与首轮试运行"),
                Sec("经验与问题", SummaryFormats.Bullet, "有效做法与暴露的卡点教训", "指引清晰降低培训成本，但异常提醒仍需补齐"),
                Sec("优化建议", SummaryFormats.Numbered, "后续迭代方向与可落地改进项", "补充截止前提醒机制，完善填报校验规则")),
            Make("bc3", SummaryDimensions.Custom, "通用提炼",
                Sec("核心结论", SummaryFormats.Paragraph, "用 1–2 句话提炼最核心的判断或结果", "整体进度可控，目前需重点跟进待确认事项并按时闭环。"),
                Sec("重点事项", SummaryFormats.Numbered, "按重要性合并整理关键信息与进展", "已确定下月执行节奏与各环节分工"),
                Sec("待跟进项", SummaryFormats.Bullet, "需要继续跟进、确认或推进的事项", "周五前汇总各组补充反馈"))
        };

        internal static string DefaultBuiltInId(string dimension) =>
            BuiltIn.FirstOrDefault(t => t.Dimension == dimension)?.Id ?? BuiltIn[0].Id;

        private static SummaryTemplate Make(string id, string dim, string name, params SummaryTemplateSection[] sections) =>
            new SummaryTemplate
            {
                Id = id,
                Dimension = dim,
                Name = name,
                IsBuiltIn = true,
                Sections = sections.ToList()
            };

        private static SummaryTemplateSection Sec(string heading, string format, string tip, params string[] examples) =>
            new SummaryTemplateSection
            {
                Heading = heading,
                Format = format,
                Tip = tip,
                Examples = examples.ToList()
            };
    }
}
