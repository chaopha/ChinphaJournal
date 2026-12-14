using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace ChinphaJournal.Services
{
    public enum ScanFilterMode
    {
        Original = 0,       // Ảnh gốc (Không quét)
        Sharpen = 1,        // Chỉ làm nét
        DocumentScan = 2,   // Quét tài liệu (Tẩy nền trắng giữ màu)
        BlackAndWhite = 3   // Đen trắng (Bản photo)
    }

    public static class DocumentScannerService
    {
        public static Point[] DefaultFullCorners() => new[]
        {
            new Point(0.0, 0.0),
            new Point(1.0, 0.0),
            new Point(1.0, 1.0),
            new Point(0.0, 1.0)
        };

        /// <summary>
        /// Tự động tìm 4 góc tờ giấy sáng trên nền bàn/bảng bằng Otsu Threshold + Connected Component + cực trị 4 góc.
        /// Trả về 4 tọa độ chuẩn hóa [0..1] theo thứ tự: Trên-Trái, Trên-Phải, Dưới-Phải, Dưới-Trái.
        /// </summary>
        public static Point[] DetectDocumentCorners(Drawing.Bitmap src)
        {
            int w = 240;
            int h = Math.Clamp((int)Math.Round(240.0 * src.Height / Math.Max(1, src.Width)), 80, 420);

            using var small = new Drawing.Bitmap(w, h, DrawingImaging.PixelFormat.Format24bppRgb);
            using (var g = Drawing.Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g.DrawImage(src, 0, 0, w, h);
            }

            var data = small.LockBits(new Drawing.Rectangle(0, 0, w, h), DrawingImaging.ImageLockMode.ReadOnly, DrawingImaging.PixelFormat.Format24bppRgb);
            int stride = data.Stride;
            byte[] buf = new byte[stride * h];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);
            small.UnlockBits(data);

            int total = w * h;
            byte[] gray = new byte[total];
            int[] hist = new int[256];
            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                for (int x = 0; x < w; x++)
                {
                    int idx = row + x * 3;
                    byte lum = (byte)((buf[idx] * 114 + buf[idx + 1] * 587 + buf[idx + 2] * 299) / 1000);
                    gray[y * w + x] = lum;
                    hist[lum]++;
                }
            }

            // Làm mịn 3x3 giảm nhiễu mặt bàn
            byte[] blur = new byte[total];
            for (int y = 1; y < h - 1; y++)
            {
                for (int x = 1; x < w - 1; x++)
                {
                    int s = gray[(y - 1) * w + x - 1] + gray[(y - 1) * w + x] + gray[(y - 1) * w + x + 1]
                          + gray[y * w + x - 1] + gray[y * w + x] + gray[y * w + x + 1]
                          + gray[(y + 1) * w + x - 1] + gray[(y + 1) * w + x] + gray[(y + 1) * w + x + 1];
                    blur[y * w + x] = (byte)(s / 9);
                }
            }

            // Tìm ngưỡng Otsu tách tờ giấy sáng khỏi nền bàn tối
            int thresh = ComputeOtsuThreshold(hist, total);
            thresh = Math.Clamp(thresh, 75, 205);

            bool[] mask = new bool[total];
            for (int i = 0; i < total; i++) mask[i] = blur[i] >= thresh;

            // Tìm vùng sáng liên thông lớn nhất (tờ giấy)
            bool[] visited = new bool[total];
            List<int> bestComp = new();
            var queue = new Queue<int>();

            for (int i = 0; i < total; i++)
            {
                if (!mask[i] || visited[i]) continue;
                var comp = new List<int>();
                visited[i] = true;
                queue.Enqueue(i);

                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    comp.Add(cur);
                    int cx = cur % w, cy = cur / w;

                    void TryAdd(int nx, int ny)
                    {
                        if (nx < 0 || nx >= w || ny < 0 || ny >= h) return;
                        int ni = ny * w + nx;
                        if (mask[ni] && !visited[ni]) { visited[ni] = true; queue.Enqueue(ni); }
                    }
                    TryAdd(cx + 1, cy); TryAdd(cx - 1, cy); TryAdd(cx, cy + 1); TryAdd(cx, cy - 1);
                }

                if (comp.Count > bestComp.Count) bestComp = comp;
            }

            double ratio = (double)bestComp.Count / total;
            if (ratio >= 0.12 && ratio <= 0.92)
            {
                int minSum = int.MaxValue, maxSum = int.MinValue;
                int maxDiff = int.MinValue, minDiff = int.MaxValue;
                Point tl = new(), tr = new(), br = new(), bl = new();

                foreach (int idx in bestComp)
                {
                    int x = idx % w, y = idx / w;
                    int sum = x + y, diff = x - y;
                    if (sum < minSum) { minSum = sum; tl = new Point(x, y); }
                    if (sum > maxSum) { maxSum = sum; br = new Point(x, y); }
                    if (diff > maxDiff) { maxDiff = diff; tr = new Point(x, y); }
                    if (diff < minDiff) { minDiff = diff; bl = new Point(x, y); }
                }

                double quadArea = Math.Abs(
                    (tl.X * tr.Y - tr.X * tl.Y) +
                    (tr.X * br.Y - br.X * tr.Y) +
                    (br.X * bl.Y - bl.X * br.Y) +
                    (bl.X * tl.Y - tl.X * bl.Y)) * 0.5;

                if (quadArea >= total * 0.10)
                {
                    return new[]
                    {
                        new Point(Math.Clamp(tl.X / w, 0, 1), Math.Clamp(tl.Y / h, 0, 1)),
                        new Point(Math.Clamp(tr.X / w, 0, 1), Math.Clamp(tr.Y / h, 0, 1)),
                        new Point(Math.Clamp(br.X / w, 0, 1), Math.Clamp(br.Y / h, 0, 1)),
                        new Point(Math.Clamp(bl.X / w, 0, 1), Math.Clamp(bl.Y / h, 0, 1))
                    };
                }
            }

            // Nếu ảnh chụp sát mép hoặc nền cùng màu -> khung lề chuẩn để người dùng tự kéo nhẹ
            return new[]
            {
                new Point(0.06, 0.06),
                new Point(0.94, 0.06),
                new Point(0.94, 0.94),
                new Point(0.06, 0.94)
            };
        }

        private static int ComputeOtsuThreshold(int[] hist, int total)
        {
            double sum = 0;
            for (int i = 0; i < 256; i++) sum += i * hist[i];
            double sumB = 0, maxVar = 0;
            int wB = 0, best = 128;

            for (int t = 0; t < 256; t++)
            {
                wB += hist[t];
                if (wB == 0) continue;
                int wF = total - wB;
                if (wF == 0) break;
                sumB += t * hist[t];
                double mB = sumB / wB;
                double mF = (sum - sumB) / wF;
                double varBetween = (double)wB * wF * (mB - mF) * (mB - mF);
                if (varBetween > maxVar) { maxVar = varBetween; best = t; }
            }
            return best;
        }

        /// <summary>
        /// Nắn phẳng góc nghiêng tờ giấy từ 4 góc chuẩn hóa rồi áp dụng bộ lọc đã chọn.
        /// </summary>
        public static Drawing.Bitmap ProcessDocument(Drawing.Bitmap src, Point[] normCorners, ScanFilterMode mode)
        {
            using var warped = WarpPerspective(src, normCorners);
            return ApplyFilter(warped, mode);
        }

        public static Drawing.Bitmap WarpPerspective(Drawing.Bitmap src, Point[] normCorners)
        {
            // Chuyển về 24bppRgb để xử lý đồng nhất
            using var rgbSrc = new Drawing.Bitmap(src.Width, src.Height, DrawingImaging.PixelFormat.Format24bppRgb);
            using (var g = Drawing.Graphics.FromImage(rgbSrc)) g.DrawImage(src, 0, 0, src.Width, src.Height);

            double sw = rgbSrc.Width - 1;
            double sh = rgbSrc.Height - 1;
            Point s0 = new(normCorners[0].X * sw, normCorners[0].Y * sh);
            Point s1 = new(normCorners[1].X * sw, normCorners[1].Y * sh);
            Point s2 = new(normCorners[2].X * sw, normCorners[2].Y * sh);
            Point s3 = new(normCorners[3].X * sw, normCorners[3].Y * sh);

            double wTop = (s1 - s0).Length, wBot = (s2 - s3).Length;
            double hLeft = (s3 - s0).Length, hRight = (s2 - s1).Length;
            double rawW = Math.Max(120, Math.Max(wTop, wBot));
            double rawH = Math.Max(120, Math.Max(hLeft, hRight));

            double scale = Math.Min(1.0, 1800.0 / Math.Max(rawW, rawH));
            int outW = Math.Max(64, (int)Math.Round(rawW * scale));
            int outH = Math.Max(64, (int)Math.Round(rawH * scale));

            // Nếu giữ nguyên toàn ảnh -> chỉ resize gọn
            bool isFull = normCorners[0].X < 0.005 && normCorners[0].Y < 0.005
                       && normCorners[1].X > 0.995 && normCorners[1].Y < 0.005
                       && normCorners[2].X > 0.995 && normCorners[2].Y > 0.995
                       && normCorners[3].X < 0.005 && normCorners[3].Y > 0.995;
            if (isFull)
            {
                var copy = new Drawing.Bitmap(outW, outH, DrawingImaging.PixelFormat.Format24bppRgb);
                using var g = Drawing.Graphics.FromImage(copy);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.DrawImage(rgbSrc, 0, 0, outW, outH);
                return copy;
            }

            Point[] dstPts = { new(0, 0), new(outW - 1, 0), new(outW - 1, outH - 1), new(0, outH - 1) };
            Point[] srcPts = { s0, s1, s2, s3 };
            if (!ComputeHomography(dstPts, srcPts, out double[] h))
            {
                var fallback = new Drawing.Bitmap(outW, outH, DrawingImaging.PixelFormat.Format24bppRgb);
                using var g = Drawing.Graphics.FromImage(fallback);
                g.DrawImage(rgbSrc, 0, 0, outW, outH);
                return fallback;
            }

            var srcData = rgbSrc.LockBits(new Drawing.Rectangle(0, 0, rgbSrc.Width, rgbSrc.Height), DrawingImaging.ImageLockMode.ReadOnly, DrawingImaging.PixelFormat.Format24bppRgb);
            byte[] srcBuf = new byte[srcData.Stride * rgbSrc.Height];
            Marshal.Copy(srcData.Scan0, srcBuf, 0, srcBuf.Length);
            int srcStride = srcData.Stride;
            int srcW = rgbSrc.Width, srcH = rgbSrc.Height;
            rgbSrc.UnlockBits(srcData);

            var dstBmp = new Drawing.Bitmap(outW, outH, DrawingImaging.PixelFormat.Format24bppRgb);
            var dstData = dstBmp.LockBits(new Drawing.Rectangle(0, 0, outW, outH), DrawingImaging.ImageLockMode.WriteOnly, DrawingImaging.PixelFormat.Format24bppRgb);
            byte[] dstBuf = new byte[dstData.Stride * outH];
            int dstStride = dstData.Stride;

            double maxSX = srcW - 1.001, maxSY = srcH - 1.001;
            for (int v = 0; v < outH; v++)
            {
                int dstRow = v * dstStride;
                for (int u = 0; u < outW; u++)
                {
                    double denom = h[6] * u + h[7] * v + 1.0;
                    if (Math.Abs(denom) < 1e-6) continue;
                    double sx = Math.Clamp((h[0] * u + h[1] * v + h[2]) / denom, 0.0, maxSX);
                    double sy = Math.Clamp((h[3] * u + h[4] * v + h[5]) / denom, 0.0, maxSY);

                    int x0 = (int)sx, y0 = (int)sy;
                    double fx = sx - x0, fy = sy - y0;
                    double w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;

                    int p00 = y0 * srcStride + x0 * 3;
                    int p10 = p00 + 3;
                    int p01 = p00 + srcStride;
                    int p11 = p01 + 3;
                    int dIdx = dstRow + u * 3;

                    for (int c = 0; c < 3; c++)
                    {
                        double val = srcBuf[p00 + c] * w00 + srcBuf[p10 + c] * w10 + srcBuf[p01 + c] * w01 + srcBuf[p11 + c] * w11;
                        dstBuf[dIdx + c] = (byte)Math.Clamp(val, 0, 255);
                    }
                }
            }

            Marshal.Copy(dstBuf, 0, dstData.Scan0, dstBuf.Length);
            dstBmp.UnlockBits(dstData);
            return dstBmp;
        }

        private static bool ComputeHomography(Point[] from, Point[] to, out double[] h)
        {
            h = new double[8];
            double[,] a = new double[8, 9];
            for (int i = 0; i < 4; i++)
            {
                double u = from[i].X, v = from[i].Y, x = to[i].X, y = to[i].Y;
                int r1 = i * 2, r2 = r1 + 1;
                a[r1, 0] = u; a[r1, 1] = v; a[r1, 2] = 1; a[r1, 6] = -u * x; a[r1, 7] = -v * x; a[r1, 8] = x;
                a[r2, 3] = u; a[r2, 4] = v; a[r2, 5] = 1; a[r2, 6] = -u * y; a[r2, 7] = -v * y; a[r2, 8] = y;
            }

            for (int col = 0; col < 8; col++)
            {
                int pivot = col;
                for (int r = col + 1; r < 8; r++)
                    if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col])) pivot = r;
                if (Math.Abs(a[pivot, col]) < 1e-10) return false;
                if (pivot != col)
                {
                    for (int k = col; k < 9; k++) (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
                }
                double div = a[col, col];
                for (int k = col; k < 9; k++) a[col, k] /= div;
                for (int r = 0; r < 8; r++)
                {
                    if (r == col) continue;
                    double factor = a[r, col];
                    for (int k = col; k < 9; k++) a[r, k] -= factor * a[col, k];
                }
            }
            for (int i = 0; i < 8; i++) h[i] = a[i, 8];
            return true;
        }

        public static Drawing.Bitmap ApplyFilter(Drawing.Bitmap src, ScanFilterMode mode)
        {
            var bmp = new Drawing.Bitmap(src.Width, src.Height, DrawingImaging.PixelFormat.Format24bppRgb);
            using (var g = Drawing.Graphics.FromImage(bmp)) g.DrawImage(src, 0, 0, src.Width, src.Height);
            if (mode == ScanFilterMode.Original) return bmp;

            int nw = bmp.Width, nh = bmp.Height;
            var data = bmp.LockBits(new Drawing.Rectangle(0, 0, nw, nh), DrawingImaging.ImageLockMode.ReadWrite, DrawingImaging.PixelFormat.Format24bppRgb);
            int stride = data.Stride;
            byte[] buf = new byte[stride * nh];
            Marshal.Copy(data.Scan0, buf, 0, buf.Length);

            if (mode == ScanFilterMode.Sharpen)
            {
                // Chỉ làm nét (Unsharp Mask + tăng tương phản nhẹ, giữ nguyên màu gốc)
                byte[] res = (byte[])buf.Clone();
                for (int y = 1; y < nh - 1; y++)
                {
                    for (int x = 1; x < nw - 1; x++)
                    {
                        int idx = y * stride + x * 3;
                        for (int c = 0; c < 3; c++)
                        {
                            int sum = buf[(y - 1) * stride + (x - 1) * 3 + c] + buf[(y - 1) * stride + x * 3 + c] + buf[(y - 1) * stride + (x + 1) * 3 + c]
                                    + buf[y * stride + (x - 1) * 3 + c] + buf[idx + c] + buf[y * stride + (x + 1) * 3 + c]
                                    + buf[(y + 1) * stride + (x - 1) * 3 + c] + buf[(y + 1) * stride + x * 3 + c] + buf[(y + 1) * stride + (x + 1) * 3 + c];
                            double avg = sum / 9.0;
                            double sharp = buf[idx + c] + 1.15 * (buf[idx + c] - avg);
                            double contrast = (sharp - 128.0) * 1.12 + 128.0;
                            res[idx + c] = (byte)Math.Clamp(contrast, 0, 255);
                        }
                    }
                }
                buf = res;
            }
            else
            {
                // Tạo bảng tổng tích lũy độ sáng nền cục bộ (Integral Image)
                int satW = nw + 1;
                long[] sat = new long[satW * (nh + 1)];
                for (int y = 0; y < nh; y++)
                {
                    long rowSum = 0; int rowOff = y * stride, satCur = (y + 1) * satW, satPrev = y * satW;
                    for (int x = 0; x < nw; x++)
                    {
                        int idx = rowOff + x * 3;
                        rowSum += (buf[idx] * 114 + buf[idx + 1] * 587 + buf[idx + 2] * 299) / 1000;
                        sat[satCur + x + 1] = sat[satPrev + x + 1] + rowSum;
                    }
                }

                int radius = Math.Clamp(Math.Min(nw, nh) / 28, 16, 40);
                for (int y = 0; y < nh; y++)
                {
                    int y1 = Math.Max(0, y - radius), y2 = Math.Min(nh - 1, y + radius), rowOff = y * stride;
                    for (int x = 0; x < nw; x++)
                    {
                        int x1 = Math.Max(0, x - radius), x2 = Math.Min(nw - 1, x + radius);
                        long sum = sat[(y2 + 1) * satW + (x2 + 1)] - sat[y1 * satW + (x2 + 1)] - sat[(y2 + 1) * satW + x1] + sat[y1 * satW + x1];
                        double bg = Math.Max(40.0, (double)sum / ((x2 - x1 + 1) * (y2 - y1 + 1)));
                        int idx = rowOff + x * 3;

                        if (mode == ScanFilterMode.DocumentScan)
                        {
                            // Quét tài liệu: khử bóng tối, tẩy nền trắng, giữ màu mực
                            for (int c = 0; c < 3; c++)
                            {
                                double norm = buf[idx + c] * 255.0 / bg;
                                buf[idx + c] = norm >= 218.0 ? (byte)255 : (byte)Math.Clamp((norm - 28.0) * (255.0 / 190.0), 0, 255);
                            }
                        }
                        else // BlackAndWhite: Đen trắng tương phản cao
                        {
                            double lum = (buf[idx] * 114 + buf[idx + 1] * 587 + buf[idx + 2] * 299) / 1000.0;
                            double norm = lum * 255.0 / bg;
                            byte bw = norm >= 210.0 ? (byte)255 : (byte)Math.Clamp((norm - 95.0) * (255.0 / 115.0), 0, 255);
                            buf[idx] = buf[idx + 1] = buf[idx + 2] = bw;
                        }
                    }
                }
            }

            Marshal.Copy(buf, 0, data.Scan0, buf.Length);
            bmp.UnlockBits(data);
            return bmp;
        }
    }
}