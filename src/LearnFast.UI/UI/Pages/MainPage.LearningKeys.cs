using System.Runtime.CompilerServices;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Exercises;
using Outcomes = LearnFast.Contracts.LearnFastDomainConstants.GradingOutcomes;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.App.UI.Pages;

/// <summary>学习页和模考的单键操作。目标按当前可见的题卡实例定位，同名题目、换题和重新排序不会串题。</summary>
public sealed partial class MainPage
{
    private readonly ConditionalWeakTable<ExerciseCardState, Ref<Element>> _answerElements = new();
    private ExerciseCardState? _revealAnswer;
    private readonly record struct AnswerTarget(ExerciseCardState Card, ContentBlockPayload? Block);

    private void BindAnswer(ElementNode node, ExerciseCardState card)
    {
        node.Ref = _answerElements.GetOrCreateValue(card);
        node.TabIndex = -1;
    }

    private void RevealAnswer(UIRoot root)
    {
        if (_revealAnswer is not { } card) return;
        _revealAnswer = null;
        if (ActiveTabId != TabStudy || !_answerElements.TryGetValue(card, out var anchor)
            || anchor.Current is not { } target || target.Root != root) return;
        // 推荐题可能在提交后换位。等新布局确定再移焦，不让旧按钮的 Enter 接着触发下一题。
        _workspaceScroll.Stop();
        // 键盘移焦沿祖先立即滚到可见处。单独启动平滑滚动会使窄窗口的下一次按键先于题面到达。
        // 推荐题重排时焦点身份可能不变，此时才需要主动请求同一元素重新定位。
        if (target.IsFocused)
            _ = _workspaceScroll.Controller.ScrollIntoView(target, ScrollAlignment.Nearest);
        else target.Focus(new FocusOptions { FocusVisible = true });
    }

    private static int OptionIndex(string key) => key is [var ch] ? ch switch
    {
        >= 'a' and <= 'z' => ch - 'a',
        >= 'A' and <= 'Z' => ch - 'A',
        >= '1' and <= '9' => ch - '1',
        _ => -1
    } : -1;

    /// <summary>单行的数值、表达式和短答可直接检查。分项评分、坐标格、配对格及多行输入留给编辑器。</summary>
    private bool HandleAnswerEnter(InputElement input)
    {
        if (_dataTask is not null) return false;
        if (ActiveTabId == TabStudy) return HandleStudyKey("Enter", input);
        if (ActiveTabId != TabExam || ExamState is not { InProgress: true, Instance.QuestionIds.Count: > 0 } exam) return false;
        return exam.Exercises.TryGetValue(exam.Instance.QuestionIds[exam.CurrentIndex], out var question)
            && ExerciseResponse.IsSingleLine(question) && HandleExamKey("Enter");
    }

    private bool HandleExamKey(string key)
    {
        if (ExamState is not { InProgress: true, ConfirmingAbandonment: false, Instance.QuestionIds.Count: > 0 } session)
            return false;
        var exam = session.Instance;
        var id = exam.QuestionIds[session.CurrentIndex];
        if (key is "ArrowLeft" or "ArrowRight" or "Enter")
        {
            // 回车只前进一题，绝不代替交卷和二次确认。左右键允许跳过尚未作答的题目。
            if (key == "Enter" && !session.HasAnswer(id)) return false;
            if (!session.SelectQuestion(session.CurrentIndex + (key == "ArrowLeft" ? -1 : 1))) return false;
            LeaveInput();
            SaveExam();
            return true;
        }
        if (!session.Exercises.TryGetValue(id, out var question) ||
            ExerciseChoices.Select(question, exam.DraftAnswers.GetValueOrDefault(id, ""), OptionIndex(key)) is not { } draft)
            return false;
        session.SetDraftAnswer(id, draft);
        SaveExam();
        return true;
    }

    private void RecordClassroomAnswer(ExercisePayload question, GradingResult grade)
    {
        _course?.RecordGrade(question, grade, false, "ask", DateTimeOffset.UtcNow);
        RefreshPlan();
    }

    private IEnumerable<AnswerTarget> VisibleAnswers(StudyPageState? study)
    {
        if (study is not null)
        {
            foreach (var block in study.VisibleBlocks)
                if (study.AskCard(block) is { } card) yield return new(card, block);
        }
        if (_course is not { ShowingPractice: true } course) yield break;
        var recommended = course.RecommendedPractice(DateTimeOffset.UtcNow);
        foreach (var card in course.Practice.OrderByDescending(c => c == recommended)) yield return new(card, null);
    }

    private bool HandleStudyKey(string key, InputElement? editor = null)
    {
        var option = OptionIndex(key);
        if (option < 0 && key is not ("Enter" or "ArrowLeft" or "ArrowRight")) return false;
        if (_studyTutorSidebarOpen || _course?.Activity == StudyActivity.Reference) return false;
        var study = _course?.Activity is null or StudyActivity.Lesson ? StudyState : null;
        if (study is { Mode: StudyWalkMode.Reading } or { ActiveCitationId: not null }) return false;

        var targets = VisibleAnswers(study).ToList();
        var focused = editor ?? Root?.FocusManager.FocusedElement;
        var index = focused is null ? -1 : targets.FindIndex(target => _answerElements.TryGetValue(target.Card, out var anchor)
            && anchor.Current?.IsInclusiveAncestorOf(focused) == true);
        if (editor is not null && (index < 0 || !ExerciseResponse.IsSingleLine(targets[index].Card.Exercise))) return false;
        if (key is "ArrowLeft" or "ArrowRight")
        {
            var direction = key == "ArrowRight" ? 1 : -1;
            if (study is not null && (index < 0 || targets[index].Block is not null)) return MoveStep(study, direction);
            return MoveTo(index < 0 ? 0 : index + direction);
        }
        if (index < 0) index = targets.FindIndex(target => target.Card.AttemptsUsed == 0);
        if (index < 0 && targets.Count > 0) index = 0;
        if (index < 0) return key == "Enter" && study is not null && MoveStep(study, 1);
        var (card, block) = targets[index];
        if (card.AwaitingGrade) return false;
        if (option >= 0)
        {
            if (ExerciseChoices.Select(card.Exercise, card.InputText, option) is not { } draft) return false;
            card.InputText = draft;
            return MoveTo(index);
        }

        // 课堂题的有效作答已解锁后文。保留重答机会，再次回车可跳到下一题，不会重复记一次错误。
        if (card.LastResult is { } last && (last.Outcome == Outcomes.Correct ||
            block is not null && last.Outcome != Outcomes.FormatError))
        {
            var next = targets.FindIndex(t => t.Card != card && t.Card.AttemptsUsed == 0);
            if (block is not null && study is not null && !study.CurrentStepHasBlockingAsk && MoveStep(study, 1)) return true;
            if (next >= 0) return MoveTo(next);
            return study is not null && MoveStep(study, 1);
        }
        // 模型评分会把文字发到所选服务，保留原来的显式评分入口。连续回车不重复提交未修改的错误答案。
        if (card.Exercise.Type == Types.OpenEnded || card.LastResult is not null || string.IsNullOrWhiteSpace(card.InputText))
            return false;
        if (editor is null) _revealAnswer = card;
        if (block is not null && study is not null)
        {
            if (study.AnswerAsk(block, card.InputText) is { } attempt) RecordClassroomAnswer(attempt.Question, attempt.Result);
            SaveStudy();
        }
        else SubmitPractice(card);
        return true;

        bool MoveTo(int position)
        {
            if (position < 0 || position >= targets.Count) return false;
            _revealAnswer = targets[position].Card;
            _workflowVersion.Value++;
            return true;
        }
    }

    private bool MoveStep(StudyPageState study, int direction)
    {
        if (!(direction > 0 ? study.TryNextStep() : study.TryPrevStep())) return false;
        StopReading();
        LeaveInput();
        _focusedAnswer = null;
        _revealAnswer = null;
        _workspaceScroll.ChangePage();
        SaveStudy();
        return true;
    }
}
