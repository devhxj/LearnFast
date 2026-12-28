using LearnFast.App.State;

namespace LearnFast.App.UI.Pages;

/// <summary>学习期间接收生成器已写盘的内容。每个活动会话至多有一次读取，密集通知合并为一次追读。</summary>
public sealed partial class MainPage
{
    private sealed record PublicationNotice(string CourseId, bool Settled);
    private PublicationNotice? _lastPublication;
    private CourseWorkspace? _refreshingPublication;

    private void AnnouncePublication(string id, bool settled)
    {
        _lastPublication = new(id, settled);
        if (_course?.Manifest.Id == id) RefreshPublishedCourse(_course);
    }

    private void RefreshPublishedCourse(CourseWorkspace course)
    {
        if (_lastPublication is not { } notice || course != _course || notice.CourseId != course.Manifest.Id
            || _refreshingPublication == course || _dataRetired || _dataRequest is not null) return;
        _refreshingPublication = course;
        RunUiAction(async () =>
        {
            CourseWorkspace.Publication? update = null;
            try { update = await course.ReadPublicationAsync(notice.Settled).ConfigureAwait(false); }
            finally
            {
                DispatchUi(() =>
                {
                    if (_refreshingPublication != course) return;
                    _refreshingPublication = null;
                    if (_course != course || _dataRetired || _dataRequest is not null) return;
                    if (!ReferenceEquals(notice, _lastPublication))
                    {
                        RefreshPublishedCourse(course);
                        return;
                    }
                    if (update is null) return;
                    var previous = course.Study?.Lesson;
                    if (!course.ApplyPublication(update, DateTimeOffset.UtcNow)) return;
                    if (!ReferenceEquals(previous, course.Study?.Lesson)) StopReading();
                    if (_focusedAnswer is { } card && !course.Practice.Contains(card)) _focusedAnswer = null;
                    _matches = null;
                    RefreshPlan();
                });
            }
        });
    }
}
