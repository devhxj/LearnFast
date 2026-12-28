using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.DocLayoutV4;
using Sdcb.SimdPaddleOCR.Models.DocumentOrientation;
using Sdcb.SimdPaddleOCR.Models.DocumentUnwarping;
using Sdcb.SimdPaddleOCR.Models.TableStructure;
using Modes = LearnFast.Contracts.LearnFastDomainConstants.OcrModes;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>仅在初次导入时调整文档几何形状。后续局部识别必须直接使用已存档的同一张页图。</summary>
public sealed partial class OcrEngineQueue
{
    private PaddleOcrDocumentOrientationClassifier? _orientation;
    private PaddleOcrLayoutDetector? _layout;
    private PaddleOcrTableStructureRecognizer? _tables;
    private PaddleOcrDocumentUnwarper? _unwarper;

    private void DisposeDocumentModels()
    {
        _orientation?.Dispose();
        _layout?.Dispose();
        _tables?.Dispose();
        _unwarper?.Dispose();
        _orientation = null;
        _layout = null;
        _tables = null;
        _unwarper = null;
    }

    /// <summary>应用相机 EXIF 后只解码一次。写出的页图、文字框、公式框和图示框共享最终的像素坐标系。</summary>
    public async Task<SourcePagePayload> ReadPhotoAsync(byte[] encoded, string mode, string pngPath,
        CancellationToken cancellationToken = default, OcrEngineProfile? profile = null)
    {
        ValidateImage(encoded);
        using var decoded = ImageCodecs.Decode(encoded, PixelFormat.Bgr24, new DecodeOptions { ApplyOrientation = true });
        return await ReadDocumentAsync(decoded.Pixels.ToArray(), decoded.Width, decoded.Height, decoded.Stride, 1,
            mode, pngPath, isPhoto: true, cancellationToken, profile).ConfigureAwait(false);
    }

    /// <summary>读取整页印刷资料。页图写入子进程暂存区，调用方再按课程包路径策略提交。</summary>
    public async Task<SourcePagePayload> ReadDocumentAsync(byte[] pixels, int width, int height, int stride,
        int pageNumber, string mode, string pngPath, bool isPhoto = false, CancellationToken cancellationToken = default,
        OcrEngineProfile? profile = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SelectProfile(profile);
            var report = new PageRecognitionPayload(Engine: _profile);
            try
            {
                if (_orientation is null)
                {
                    using var model = DocumentOrientationModel.OpenRead();
                    _orientation = new(model, new() { Backend = Backend });
                }
                var orientation = _orientation.Classify(pixels, width, height, stride);
                var degrees = orientation.OrientationDegrees;
                report = report with { OrientationDegrees = degrees, OrientationConfidence = orientation.Score };
                // 不从竖排字框猜照片方向。只有整页分类器高度确信时才按其协议逆时针转正。
                if (degrees != 0 && orientation.Score >= 0.90f)
                {
                    var rotated = new byte[checked(width * height * 3)];
                    PaddleOcrDocumentRotation.Rotate(pixels, width, height, stride, ImagePixelFormat.Bgr24, degrees, rotated);
                    (width, height) = PaddleOcrDocumentRotation.RotatedSize(width, height, degrees);
                    pixels = rotated;
                    stride = width * 3;
                    report = report with { RotationApplied = true };
                }
                if (isPhoto && mode == Modes.Photo)
                {
                    if (_unwarper is null)
                    {
                        using var model = DocumentUnwarpingModel.OpenRead();
                        _unwarper = new(model, new() { Backend = Backend });
                    }
                    pixels = _unwarper.Unwarp(pixels, width, height, stride);
                    stride = width * 3;
                    report = report with { Unwarped = true };
                }
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                // 辅助模型有独立的尺寸限制和运行时要求。原图仍可识别，面板需说明降级。
                report = report with { UsedFallback = true };
            }

            cancellationToken.ThrowIfCancellationRequested();
            BgrImageEncoder.SaveBgr24AsPng(pixels, width, height, stride, pngPath);
            var page = new SourcePagePayload
            {
                PageNumber = pageNumber, Status = Status.PendingOcr, ImagePath = Path.GetFileName(pngPath),
                Recognition = report
            };
            try
            {
                var engine = await GetEngineAsync(cancellationToken).ConfigureAwait(false);
                var detected = engine.Run(pixels, width, height, stride).Lines ?? [];
                var lines = detected.Where(l => !string.IsNullOrWhiteSpace(l.Text))
                    .Select(l => new OcrLinePayload(l.Text.Trim(), NormalizeLineBox(l.Box, 0, 0, width, height),
                        Math.Clamp(l.RecognitionScore, 0.0, 1.0))).ToList();
                page = page with
                {
                    Status = lines.Count > 0 ? Status.PendingCheck : Status.PendingOcr,
                    Lines = lines, Text = string.Join('\n', lines.Select(l => l.Text))
                };
                // 快速模式只在并排正文有串栏风险时取版面阅读顺序。不能因此改变行数、
                // 提取图示或将表格转成 HTML，这些结构由用户显式选择的文档和照片模式负责。
                var extractStructure = mode is Modes.Document or Modes.Photo;
                if (extractStructure || OcrReadingOrder.HasParallelText(lines, width, height))
                    page = AnalyzeLayout(page, pixels, width, height, stride, extractStructure, cancellationToken);
                if (page.FigureRegions.Count > 0)
                {
                    var figures = new List<FigureRegionPayload>(page.FigureRegions.Count);
                    foreach (var figure in page.FigureRegions)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var name = $"crop-{pageNumber:D4}-{figures.Count + 1:D3}.png";
                        var crop = PageImageCrop.FromBgr24(pixels, width, height, stride,
                            PageBox.From(figure.Box) ?? throw new InvalidDataException("图示坐标无效。"));
                        BgrImageEncoder.SaveBgr24AsPng(crop.Pixels, crop.Width, crop.Height, crop.Stride,
                            Path.Combine(Path.GetDirectoryName(pngPath)!, name));
                        figures.Add(figure with { CropPath = name });
                    }
                    page = page with { FigureRegions = figures };
                }
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                // 版面分析失败不丢掉已识别文字。基础识别失败也保留页图供手工补录。
                page = page with { Recognition = report with { UsedFallback = true } };
            }
            return page;
        }
        finally { _gate.Release(); }
    }

    private static bool Recoverable(Exception ex) => ex is not (OperationCanceledException or OutOfMemoryException
        or StackOverflowException or AccessViolationException);

    [GeneratedRegex(@"__ocr([0-9]+)__")]
    private static partial Regex CellReference();

    private SourcePagePayload AnalyzeLayout(SourcePagePayload page, byte[] pixels, int width, int height,
        int stride, bool extractStructure, CancellationToken cancellationToken)
    {
        if (_layout is null)
        {
            using var model = DocLayoutV4Model.OpenRead();
            _layout = new(model, new() { Backend = Backend });
        }
        var regions = _layout.Detect(pixels, width, height, stride).Where(r => r.Width > 0 && r.Height > 0).ToArray();
        var formulas = new List<FormulaRegionPayload>();
        var figures = new List<FigureRegionPayload>();
        var lines = new List<OcrLinePayload>();
        var pending = new List<OcrLinePayload>(page.Lines);
        var tables = 0;

        // DocLayoutV4 返回阅读顺序。每一行只分配给首个包含中心点的区域，未覆盖的行仍保留。
        // 标签属于该模型的输出协议，不能从显示名、识别文字或图注猜测区域类型。
        for (var i = 0; i < regions.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var r = regions[i];
            bool Includes(OcrLinePayload line)
            {
                var x = (line.Box[0] + line.Box[2] / 2) * width;
                var y = (line.Box[1] + line.Box[3] / 2) * height;
                return x >= r.X1 && x < r.X2 && y >= r.Y1 && y < r.Y2;
            }

            var members = pending.Where(Includes).ToList();
            pending.RemoveAll(Includes);
            if (!extractStructure)
            {
                lines.AddRange(members);
                continue;
            }
            double[] box = [(double)r.X1 / width, (double)r.Y1 / height, (double)r.Width / width, (double)r.Height / height];
            var id = $"layout-{i + 1}";
            if (r.Label is "formula" or "display_formula" or "inline_formula") formulas.Add(new(id, box));
            if (r.Label is "image" or "chart" or "figure") figures.Add(new(id, box));
            if (r.Label == "table" && members.Count > 0)
            {
                if (_tables is null)
                {
                    using var model = TableStructureModel.OpenRead();
                    _tables = new(model, TableStructureModel.ReadDictionary(), new() { Backend = Backend });
                }
                var structure = _tables.Recognize(pixels.AsSpan(r.SourceOffset(stride)), r.Width, r.Height, stride);
                if (structure.Cells.Any())
                {
                    // Merge 会把区域之外的文字也分配给最近单元格。只传入表内行，并按原行下标回填，
                    // 即使两行文字相同，也能保留未匹配的原文。表格 HTML 在课程包内始终只是纯文本。
                    var cells = members.Select((line, index) => new PaddleOcrTableText(
                        (float)(line.Box[0] * width), (float)(line.Box[1] * height),
                        (float)((line.Box[0] + line.Box[2]) * width), (float)((line.Box[1] + line.Box[3]) * height),
                        FormattableString.Invariant($"__ocr{index}__"))).ToArray();
                    var template = PaddleOcrTableRecognition.Merge(structure, cells, r.X1, r.Y1, width, height);
                    var matched = new bool[members.Count];
                    var html = CellReference().Replace(template, match =>
                    {
                        var index = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                        matched[index] = true;
                        return WebUtility.HtmlEncode(members[index].Text);
                    });
                    var missing = members.Where((_, index) => !matched[index]).ToList();
                    if (missing.Count < members.Count)
                    {
                        lines.Add(new(html, box, Math.Min(structure.Score, members.Min(l => l.Confidence)),
                            OriginalText: string.Join(' ', members.Select(l => l.Text)), IsTable: true));
                        members = missing;
                        tables++;
                    }
                }
            }
            lines.AddRange(members);
        }
        lines.AddRange(pending);
        return page with
        {
            Recognition = page.Recognition! with { LayoutRegions = regions.Length, Tables = tables },
            Text = string.Join('\n', lines.Select(l => l.Text)), Lines = lines,
            FormulaRegions = formulas, FigureRegions = figures
        };
    }
}
