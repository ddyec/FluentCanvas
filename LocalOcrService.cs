using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RapidOcrNet;
using SkiaSharp;

namespace FluentCanvas;

public sealed class LocalOcrService : IDisposable
{
	private readonly SemaphoreSlim _runGate = new SemaphoreSlim(1, 1);

	private readonly string _baseDirectory;

	private RapidOcr? _engine;

	private RapidOcrOptions? _options;

	private bool _disposed;

	public bool IsReady => _engine != null;

	public LocalOcrService(string? baseDirectory = null)
	{
		_baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
	}

	public async Task<LocalOcrResult> RecognizeAsync(byte[] pngBytes, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		ArgumentNullException.ThrowIfNull(pngBytes, "pngBytes");
		if (pngBytes.Length == 0)
		{
			throw new ArgumentException("OCR 输入图片为空。", "pngBytes");
		}
		await _runGate.WaitAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		try
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			EnsureInitialized();
			using SKData data = SKData.CreateCopy(pngBytes);
			using SKBitmap bitmap = SKBitmap.Decode(data) ?? throw new InvalidDataException("OCR 无法解码输入图片。");
			if (Math.Max(bitmap.Width, bitmap.Height) > 12000 || (long)bitmap.Width * (long)bitmap.Height > 40000000)
			{
				throw new InvalidDataException("OCR 输入图片过大；请先缩小图片或使用区域框选。最大长边 12000 像素、总像素 4000 万。");
			}
			RapidOcr engine = _engine ?? throw new InvalidOperationException("本地 OCR 引擎初始化失败。");
			RapidOcrOptions options = _options ?? throw new InvalidOperationException("本地 OCR 配置初始化失败。");
			return new LocalOcrResult((from block in (await engine.DetectAsync(bitmap, options, null, cancellationToken).ConfigureAwait(continueOnCapturedContext: false)).TextBlocks
				where !string.IsNullOrWhiteSpace(block.Text)
				select new LocalOcrLine(block.Text.Trim(), block.BoxScore, block.BoxPoints.Select((SKPointI point) => new LocalOcrPoint(point.X, point.Y)).ToArray())).ToArray());
		}
		finally
		{
			_runGate.Release();
		}
	}

	private void EnsureInitialized()
	{
		if (_engine != null)
		{
			return;
		}
		string path = Path.Combine(_baseDirectory, "models", "v5");
		string path2 = Path.Combine(_baseDirectory, "Assets", "OcrModels");
		string text = Path.Combine(path, "ch_PP-OCRv5_mobile_det.onnx");
		string text2 = Path.Combine(path, "ch_PP-LCNet_x0_25_textline_ori_cls_mobile.onnx");
		string text3 = Path.Combine(path2, "ch_PP-OCRv5_rec_mobile.onnx");
		string text4 = Path.Combine(path2, "ppocrv5_dict.txt");
		string[] array = new string[4] { text, text2, text3, text4 };
		foreach (string text5 in array)
		{
			if (!File.Exists(text5))
			{
				throw new FileNotFoundException("OCR 模型资源缺失：" + text5, text5);
			}
		}
		RapidOcr rapidOcr = new RapidOcr();
		try
		{
			rapidOcr.InitModels(text, text2, text3, text4, 2);
			_options = RapidOcrOptions.Default with
			{
				ImgResize = 1536,
				TextScore = 0.5f
			};
			_engine = rapidOcr;
		}
		catch
		{
			rapidOcr.Dispose();
			throw;
		}
	}

	public void Dispose()
	{
		_runGate.Wait();
		try
		{
			if (_disposed) return;
			_disposed = true;
			_engine?.Dispose();
			_engine = null;
		}
		finally { _runGate.Release(); }
	}
}
