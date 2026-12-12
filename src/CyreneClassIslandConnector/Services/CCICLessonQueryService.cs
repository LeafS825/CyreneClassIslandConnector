using System.Text.Json.Nodes;
using ClassIsland.Core.Abstractions.Services;
using ClassIsland.Shared.Enums;
using ClassIsland.Shared.Models.Profile;

namespace CyreneClassIslandConnector.Services;

/// <summary>
/// 课表查询服务：把 ClassIsland 的课程状态整理成 CCIC 协议结构。
/// </summary>
public class CCICLessonQueryService
{
    private readonly ILessonsService _lessons;
    private readonly IProfileService _profile;

    public CCICLessonQueryService(ILessonsService lessons, IProfileService profile)
    {
        _lessons = lessons;
        _profile = profile;
    }

    /// <summary>
    /// 获取当日课表。<c>getTodayLessons</c>
    /// </summary>
    public JsonObject GetTodayLessons()
    {
        var plan = _lessons.CurrentClassPlan ?? _lessons.GetClassPlanByDate(DateTime.Today, out _);
        var date = DateTime.Today;
        var array = new JsonArray();

        if (plan == null)
        {
            return new JsonObject
            {
                ["date"] = date.ToString("yyyy-MM-dd"),
                ["lessons"] = array,
                ["available"] = false,
                ["reason"] = "no-class-plan",
                ["source"] = "classisland"
            };
        }

        var lessons = plan.Classes
            .Where(info => info is { IsEnabled: true } && info.CurrentTimeLayoutItem.TimeType == 0)
            .Select(BuildLessonEntry)
            .Where(entry => entry != null)
            .Select(entry => entry!)
            .OrderBy(entry => entry.Start)
            .ToList();

        var currentItem = _lessons.CurrentTimeLayoutItem;
        var currentIndex = -1;
        if (_lessons.CurrentState == TimeState.OnClass)
        {
            currentIndex = lessons.FindIndex(x => ReferenceEquals(x.Item, currentItem) || x.Start == currentItem.StartTime);
        }

        for (var i = 0; i < lessons.Count; i++)
        {
            var lesson = lessons[i];
            array.Add(new JsonObject
            {
                ["index"] = i + 1,
                ["subject"] = lesson.Subject,
                ["teacher"] = lesson.Teacher,
                ["startAt"] = FormatTime(lesson.Start),
                ["endAt"] = FormatTime(lesson.End),
                ["isCurrent"] = i == currentIndex,
                ["isPast"] = lesson.End <= DateTime.Now.TimeOfDay && i != currentIndex,
                ["durationMinutes"] = Math.Max(0, (int)Math.Round((lesson.End - lesson.Start).TotalMinutes))
            });
        }

        return new JsonObject
        {
            ["date"] = date.ToString("yyyy-MM-dd"),
            ["lessons"] = array,
            ["available"] = true,
            ["planName"] = plan.Name ?? "",
            ["count"] = array.Count,
            ["source"] = "classisland"
        };
    }

    /// <summary>
    /// 获取当前课程状态。<c>getCurrent</c>
    /// 按照协议约定：只有处于"上课"状态才返回课程信息，课间与其它状态一律返回 <c>none</c>。
    /// </summary>
    public JsonObject GetCurrent()
    {
        var state = _lessons.CurrentState;
        if (state != TimeState.OnClass)
        {
            return new JsonObject
            {
                ["state"] = "none",
                ["rawState"] = state.ToString(),
                ["reason"] = state switch
                {
                    TimeState.Breaking => "breaking",
                    TimeState.AfterSchool => "after-school",
                    TimeState.PrepareOnClass => "prepare-on-class",
                    _ => "not-in-lesson"
                },
                ["serverTime"] = DateTime.Now.ToString("HH:mm:ss")
            };
        }

        var subject = _lessons.CurrentSubject;
        var item = _lessons.CurrentTimeLayoutItem;
        var index = GetCurrentLessonIndex();

        return new JsonObject
        {
            ["state"] = "class",
            ["rawState"] = state.ToString(),
            ["subject"] = subject?.Name ?? "",
            ["subjectInitial"] = subject?.Initial ?? "",
            ["teacher"] = subject?.TeacherName ?? "",
            ["startAt"] = FormatTime(item.StartTime),
            ["endAt"] = FormatTime(item.EndTime),
            ["leftSeconds"] = Math.Max(0, (int)(item.EndTime - DateTime.Now.TimeOfDay).TotalSeconds),
            ["elapsedSeconds"] = Math.Max(0, (int)(DateTime.Now.TimeOfDay - item.StartTime).TotalSeconds),
            ["lessonIndex"] = index,
            ["serverTime"] = DateTime.Now.ToString("HH:mm:ss")
        };
    }

    /// <summary>
    /// 当前课程在当日课表中的序号（1 起）。未找到返回 0。
    /// </summary>
    public int GetCurrentLessonIndex()
    {
        var plan = _lessons.CurrentClassPlan;
        if (plan == null || _lessons.CurrentState != TimeState.OnClass)
        {
            return 0;
        }

        var current = _lessons.CurrentTimeLayoutItem;
        var order = 0;
        foreach (var info in plan.Classes)
        {
            if (!info.IsEnabled || info.CurrentTimeLayoutItem.TimeType != 0)
            {
                continue;
            }

            order++;
            if (ReferenceEquals(info.CurrentTimeLayoutItem, current) || info.CurrentTimeLayoutItem.StartTime == current.StartTime)
            {
                return order;
            }
        }

        return 0;
    }

    /// <summary>
    /// 当前科目名（课间返回课间名，无课返回空串）。
    /// </summary>
    public string GetCurrentSubjectName()
    {
        if (_lessons.CurrentState != TimeState.OnClass)
        {
            return "";
        }

        return _lessons.CurrentSubject?.Name ?? "";
    }

    /// <summary>
    /// 当日课表状态摘要，用于 Dock 组件展示。
    /// </summary>
    public (string State, string Subject, string Range, int LessonIndex, int LessonCount) GetSummary()
    {
        var plan = _lessons.CurrentClassPlan;
        var count = plan?.Classes.Count(x => x.IsEnabled && x.CurrentTimeLayoutItem.TimeType == 0) ?? 0;
        var state = _lessons.CurrentState;
        var subject = state == TimeState.OnClass ? _lessons.CurrentSubject?.Name ?? "" : "";
        var range = "";
        if (state == TimeState.OnClass)
        {
            var item = _lessons.CurrentTimeLayoutItem;
            range = $"{FormatTime(item.StartTime)} - {FormatTime(item.EndTime)}";
        }

        return (state.ToString(), subject, range, GetCurrentLessonIndex(), count);
    }

    private sealed record LessonEntry(TimeLayoutItem Item, string Subject, string Teacher, TimeSpan Start, TimeSpan End);

    private LessonEntry? BuildLessonEntry(ClassInfo info)
    {
        var item = info.CurrentTimeLayoutItem;
        if (item == null)
        {
            return null;
        }

        var subject = ResolveSubject(info.SubjectId);
        return new LessonEntry(item, subject?.Name ?? "未命名课程", subject?.TeacherName ?? "", item.StartTime, item.EndTime);
    }

    private Subject? ResolveSubject(Guid subjectId)
    {
        if (subjectId == Guid.Empty)
        {
            return null;
        }

        var subjects = _profile.Profile?.Subjects;
        if (subjects != null && subjects.TryGetValue(subjectId, out var subject))
        {
            return subject;
        }

        return null;
    }

    internal static string FormatTime(TimeSpan time) => $"{time.Hours:D2}:{time.Minutes:D2}";
}
