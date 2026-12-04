using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace DPL.Services;

/// <summary>
/// 皮肤头部头像：从完整的 64x64 皮肤原图里裁出基础脸（8,8）和头发/帽子外层（40,8），
/// 按 Minecraft 标准 UV 在本地叠加绘制，因此第三方接口返回的“残缺 2D 头像”不再需要。
/// </summary>
public sealed class SkinHeadImage : IImage, IDisposable
{
    private const int HeadPixels = 8;

    private readonly Bitmap _skin;
    private readonly bool _hasHeadOverlay;
    private readonly double _dipPerPixel;

    /// <summary>用完整皮肤图构造头像；外层是否存在由图片尺寸决定（64x32 视为旧版，无外层）。</summary>
    public SkinHeadImage(Bitmap skin)
    {
        _skin = skin;

        var pixelSize = skin.PixelSize;
        _dipPerPixel = pixelSize.Width > 0 ? skin.Size.Width / pixelSize.Width : 1;

        // 1.8 之后才有独立的头部外层；64x32 旧皮肤直接只画基础脸。
        _hasHeadOverlay = pixelSize.Width >= 64 && pixelSize.Height >= 64;
    }

    /// <inheritdoc />
    public Size Size => new(HeadPixels, HeadPixels);

    /// <summary>从本地 PNG 加载皮肤并生成头像；失败返回 null。</summary>
    public static SkinHeadImage? FromFile(string path)
    {
        try
        {
            return new SkinHeadImage(new Bitmap(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>从程序集资源加载内置皮肤（Steve / Alex）并生成头像；失败返回 null。</summary>
    public static SkinHeadImage? FromAsset(string assetUri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(assetUri));
            return new SkinHeadImage(new Bitmap(stream));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>先画基础脸，再把透明的头发/帽子层叠在上面。</summary>
    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
    {
        // 强制最近邻采样：即使宿主控件没有设置 RenderOptions，合成出来的像素边缘也不会糊。
        using (context.PushRenderOptions(new RenderOptions
               {
                   BitmapInterpolationMode = BitmapInterpolationMode.None,
               }))
        {
            if (!_hasHeadOverlay)
            {
                // 旧版 64x32 没有外层，直接画基础脸。
                context.DrawImage(_skin, ToRect(8, 8), destRect);
                return;
            }

            // 以 PCL 的效果为准：外层（帽子/头发）按 8 个皮肤像素铺满整个目标方形，
            // 基础脸按 6:7 的比例居中画得更小一点，外层就会在左右和下方伸出头发，
            // 形成正脸 + 两侧头发、而不是一块圆角正方形。
            var side = Math.Min(destRect.Width, destRect.Height);
            var hatRect = new Rect(
                destRect.Center.X - side / 2,
                destRect.Center.Y - side / 2,
                side,
                side);

            var baseSize = side * 6d / 7d;
            var baseRect = new Rect(
                hatRect.Center.X - baseSize / 2,
                hatRect.Center.Y - baseSize / 2,
                baseSize,
                baseSize);

            context.DrawImage(_skin, ToRect(8, 8), baseRect);
            context.DrawImage(_skin, ToRect(40, 8), hatRect);
        }
    }

    /// <inheritdoc />
    public void Dispose() => _skin.Dispose();

    private Rect ToRect(int x, int y)
        => new(x * _dipPerPixel, y * _dipPerPixel, HeadPixels * _dipPerPixel, HeadPixels * _dipPerPixel);
}
