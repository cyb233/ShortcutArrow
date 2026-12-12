using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ShortcutArrow
{
    internal sealed class ImageTooLargeException : Exception { }

    internal static class OverlayIcon
    {
        internal const int MaxIconBytes = 512 * 1024;
        private const int IconHeaderBytes = 6;
        private const int DirectoryEntryBytes = 16;
        private const int BitmapHeaderBytes = 40;
        private const int BitsPerPixel = 32;
        private const int BytesPerPixel = BitsPerPixel / 8;
        private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };

        /// <summary>选取图片帧，校正方向，返回与原文件流独立的位图。</summary>
        internal static BitmapSource LoadImage(string path)
        {
            using (FileStream file = File.OpenRead(path))
            {
                BitmapDecoder decoder = BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
                BitmapFrame frame = decoder is IconBitmapDecoder
                    ? decoder.Frames.OrderByDescending(item => (long)item.PixelWidth * item.PixelHeight)
                        .ThenByDescending(item => item.Format.BitsPerPixel).First()
                    : decoder.Frames[0];
                if (frame.PixelWidth < 1 || frame.PixelHeight < 1) throw new InvalidDataException();
                if ((long)frame.PixelWidth * frame.PixelHeight > 100000000) throw new ImageTooLargeException();

                BitmapSource source = frame;
                int edge = Math.Max(frame.PixelWidth, frame.PixelHeight);
                if (edge > 512)
                {
                    source = new TransformedBitmap(source, new ScaleTransform(
                        Math.Max(1.0 / frame.PixelWidth, 512.0 / edge), Math.Max(1.0 / frame.PixelHeight, 512.0 / edge)));
                }
                source = Orient(source, frame);
                source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

                int stride = source.PixelWidth * BytesPerPixel;
                byte[] pixels = new byte[stride * source.PixelHeight];
                source.CopyPixels(pixels, stride, 0);
                BitmapSource independent = BitmapSource.Create(source.PixelWidth, source.PixelHeight, 96, 96,
                    PixelFormats.Bgra32, null, pixels, stride);
                independent.Freeze();
                return independent;
            }
        }

        /// <summary>按 EXIF 方向旋转或镜像图片，缺失方向信息时保留原图。</summary>
        private static BitmapSource Orient(BitmapSource source, BitmapFrame frame)
        {
            ushort orientation = 1;
            try
            {
                BitmapMetadata metadata = frame.Metadata as BitmapMetadata;
                if (metadata != null)
                {
                    // JPEG 的 EXIF 目录位于 APP1 段中，TIFF 直接读取 IFD。
                    string query = metadata.Format == "jpg" ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}";
                    object value = metadata.GetQuery(query);
                    if (value is ushort) orientation = (ushort)value;
                }
            }
            catch (NotSupportedException) { }
            catch (ArgumentException) { }

            Matrix matrix;
            switch (orientation)
            {
                case 2: matrix = new Matrix(-1, 0, 0, 1, 0, 0); break;
                case 3: matrix = new Matrix(-1, 0, 0, -1, 0, 0); break;
                case 4: matrix = new Matrix(1, 0, 0, -1, 0, 0); break;
                case 5: matrix = new Matrix(0, 1, 1, 0, 0, 0); break;
                case 6: matrix = new Matrix(0, 1, -1, 0, 0, 0); break;
                case 7: matrix = new Matrix(0, -1, -1, 0, 0, 0); break;
                case 8: matrix = new Matrix(0, -1, 1, 0, 0, 0); break;
                default: return source;
            }
            return new TransformedBitmap(source, new MatrixTransform(matrix));
        }

        /// <summary>将图片等比放到透明画布左下角，空图片生成全透明帧。</summary>
        internal static BitmapSource Render(BitmapSource source, int size)
        {
            DrawingVisual visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (DrawingContext drawing = visual.RenderOpen())
            {
                if (source != null)
                {
                    int box = (int)Math.Round(size * 0.47);
                    double scale = (double)box / Math.Max(source.PixelWidth, source.PixelHeight);
                    int width = Math.Max(1, (int)Math.Round(source.PixelWidth * scale));
                    int height = Math.Max(1, (int)Math.Round(source.PixelHeight * scale));
                    drawing.DrawImage(source, new Rect((box - width) / 2, size - box + (box - height) / 2, width, height));
                }
            }
            RenderTargetBitmap canvas = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            canvas.Render(visual);
            canvas.Freeze();
            return canvas;
        }

        /// <summary>写入 ICO 目录和多尺寸位图帧，供不同缩放级别的 Explorer 使用。</summary>
        internal static byte[] Encode(BitmapSource image)
        {
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)Sizes.Length);
                int offset = IconHeaderBytes + Sizes.Length * DirectoryEntryBytes;
                foreach (int size in Sizes)
                {
                    int bytes = FrameBytes(size);
                    byte dimension = (byte)(size % 256); // ICO 目录以 0 表示 256 像素。
                    writer.Write(dimension);
                    writer.Write(dimension);
                    writer.Write((ushort)0);
                    writer.Write((ushort)1);
                    writer.Write((ushort)BitsPerPixel);
                    writer.Write(bytes);
                    writer.Write(offset);
                    offset += bytes;
                }
                foreach (int size in Sizes)
                    WriteFrame(writer, Render(image, size), size);
                return stream.ToArray();
            }
        }

        /// <summary>计算 1 位透明掩码的行字节数，按 4 字节对齐。</summary>
        private static int MaskStride(int size)
        {
            return (size + 31) / 32 * 4;
        }

        /// <summary>计算单帧的位图头、像素和透明掩码总长度。</summary>
        private static int FrameBytes(int size)
        {
            return BitmapHeaderBytes + (size * BytesPerPixel + MaskStride(size)) * size;
        }

        /// <summary>将 32 位 BGRA 像素和 1 位透明掩码按自下而上的顺序写入 ICO。</summary>
        private static void WriteFrame(BinaryWriter writer, BitmapSource frame, int size)
        {
            int stride = size * BytesPerPixel;
            int maskStride = MaskStride(size);
            byte[] pixels = new byte[stride * size];
            byte[] mask = new byte[maskStride * size];
            new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, stride, 0);
            writer.Write(BitmapHeaderBytes);
            writer.Write(size);
            writer.Write(size * 2); // DIB 高度包含像素和掩码两部分。
            writer.Write((ushort)1);
            writer.Write((ushort)BitsPerPixel);
            for (int index = 0; index < 6; index++) writer.Write(0);
            for (int row = size - 1; row >= 0; row--)
            {
                writer.Write(pixels, row * stride, stride);
                for (int column = 0; column < size; column++)
                    if (pixels[row * stride + column * BytesPerPixel + 3] == 0)
                        mask[(size - 1 - row) * maskStride + column / 8] |= (byte)(0x80 >> (column % 8));
            }
            writer.Write(mask);
        }

        /// <summary>管理员进程写盘前，验证 ICO 的目录、帧偏移和位图头。</summary>
        internal static bool HasExpectedLayout(byte[] data)
        {
            int directoryEnd = IconHeaderBytes + Sizes.Length * DirectoryEntryBytes;
            int expectedSize = directoryEnd + Sizes.Sum(size => FrameBytes(size));
            if (data.Length != expectedSize) return false;
            using (BinaryReader reader = new BinaryReader(new MemoryStream(data)))
            {
                if (reader.ReadUInt16() != 0 || reader.ReadUInt16() != 1 || reader.ReadUInt16() != Sizes.Length) return false;
                int offset = directoryEnd;
                foreach (int size in Sizes)
                {
                    byte dimension = (byte)(size % 256);
                    if (reader.ReadByte() != dimension || reader.ReadByte() != dimension || reader.ReadUInt16() != 0 ||
                        reader.ReadUInt16() != 1 || reader.ReadUInt16() != BitsPerPixel || reader.ReadInt32() != FrameBytes(size) ||
                        reader.ReadInt32() != offset) return false;
                    if (BitConverter.ToInt32(data, offset) != BitmapHeaderBytes || BitConverter.ToInt32(data, offset + 4) != size ||
                        BitConverter.ToInt32(data, offset + 8) != size * 2 || BitConverter.ToUInt16(data, offset + 12) != 1 ||
                        BitConverter.ToUInt16(data, offset + 14) != BitsPerPixel)
                        return false;
                    for (int field = 16; field < BitmapHeaderBytes; field += sizeof(int))
                        if (BitConverter.ToInt32(data, offset + field) != 0) return false;
                    offset += FrameBytes(size);
                }
                return true;
            }
        }
    }
}
