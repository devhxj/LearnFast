using System.Globalization;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;

namespace LearnFast.App.State;

/// <summary>学习者的预测折线。画布坐标归一化为左上 (0,0)、右下 (1,1)，不从答案推断纵轴或补齐未画过的区间。</summary>
public sealed class PredictionPlot
{
    public IReadOnlyList<double> Positions { get; }
    public PredictionRangePayload Range { get; private set; }
    public string[] Samples { get; }
    public bool CanResize { get; }
    private int? _previous;
    private double _previousY;

    public PredictionPlot(ExercisePayload exercise, string draft)
    {
        Positions = GradingEngine.SamplePositions(exercise);
        Samples = GradingEngine.ReadSamples(exercise, draft);
        CanResize = exercise.PredictionYRange is null;
        Range = exercise.PredictionYRange ?? new(-1, 1);
        if (!CanResize) return;
        foreach (var text in Samples)
            if (GradingEngine.TrySample(text, out var y) && Math.Abs(y) > Range.Max) ResizeTo(Math.Abs(y));
    }

    /// <summary>无纵轴声明的旧题允许调整量程。只改变坐标变换，保留原始输入。</summary>
    public void Resize(double factor)
    {
        if (CanResize) ResizeTo(Range.Max * factor);
    }

    private void ResizeTo(double radius)
    {
        if (radius > 0 && double.IsFinite(radius * 2)) Range = new(-radius, radius);
    }

    public double X(int index) => Positions.Count <= 1 ? .5 :
        (Positions[index] - Positions[0]) / (Positions[^1] - Positions[0]);

    public double? Y(int index) => GradingEngine.TrySample(Samples[index], out var y) && y >= Range.Min && y <= Range.Max
        ? (Range.Max - y) / (Range.Max - Range.Min) : null;

    public bool IsDrawable => GradingEngine.ValidPredictionAxes(Positions, Range);

    /// <summary>选取最近的公开采样点。拖动越过多个采样点时按真实横坐标插值，反向移动同样适用。</summary>
    public void Draw(double horizontal, double vertical)
    {
        if (!IsDrawable || !double.IsFinite(horizontal) || !double.IsFinite(vertical)) return;
        var index = Enumerable.Range(0, Positions.Count).MinBy(i => Math.Abs(X(i) - horizontal));
        var y = vertical <= 0 ? Range.Max : vertical >= 1 ? Range.Min : Range.Max - vertical * (Range.Max - Range.Min);
        if (_previous is { } from && from != index)
        {
            var step = Math.Sign(index - from);
            for (var i = from + step; i != index; i += step)
            {
                var t = (Positions[i] - Positions[from]) / (Positions[index] - Positions[from]);
                Samples[i] = (_previousY + t * (y - _previousY)).ToString("G12", CultureInfo.InvariantCulture);
            }
        }
        Samples[index] = y.ToString("G12", CultureInfo.InvariantCulture);
        (_previous, _previousY) = (index, y);
    }

    public void EndStroke() => _previous = null;
}
