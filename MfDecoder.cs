// SPDX-License-Identifier: MIT
// Copyright (c) 2026 star (LockShowPaper)
// MfDecoder.cs —— 用 Windows 自带 Media Foundation 直接解码 mp4（零第三方 DLL）
//   · 不需要 ffmpeg、不需要抽帧、不占磁盘
//   · 输出直接按目标尺寸（由 MF 的 Video Processor 硬件缩放+色彩转换），绘制时 1:1 贴
//   · 循环播放由 SetCurrentPosition 回零实现，无重开文件开销
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace MSS
{
    #region Media Foundation 接口声明（vtable 顺序必须与 mfreadwrite.h / mfobjects.h 一致）

    [ComImport, Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFAttributes
    {
        [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType(ref Guid guidKey, out uint pType);
        [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr pValue, out int pbResult);
        [PreserveSig] int Compare(IMFAttributes pTheirs, uint matchType, out int pbResult);
        [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, IntPtr pcchLength);
        [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(ref Guid guidKey, IntPtr pBuf, uint cbBufSize, IntPtr pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem(ref Guid guidKey, IntPtr pValue);
        [PreserveSig] int DeleteItem(ref Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IMFAttributes pDest);
    }

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFMediaType : IMFAttributes
    {
        [PreserveSig] int GetMajorType(out Guid pguidMajorType);
        [PreserveSig] int IsCompressedFormat(out int pfCompressed);
        [PreserveSig] int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
        [PreserveSig] int GetRepresentation(ref Guid guidRepresentation, out IntPtr ppvRepresentation);
        [PreserveSig] int FreeRepresentation(ref Guid guidRepresentation, IntPtr pvRepresentation);
    }

    [ComImport, Guid("045fa593-8799-42b8-bc8d-8968c6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
        [PreserveSig] int Unlock();
        [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
        [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
        [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
    }

    /// <summary>
    /// IMFSample —— ★ 必须【扁平化】声明，不能 : IMFAttributes
    ///   实测（2026-11-13）：.NET 的 COM 互操作不会把基接口方法排进派生接口的 vtable，
    ///   若写成 IMFSample : IMFAttributes，则 IMFSample 自己的方法全部错位：
    ///     GetBufferCount → 落到 IMFAttributes::GetDouble   → 返回 0xC00D36E6 (ATTRIBUTENOTFOUND)
    ///     GetSampleTime  → 落到 IMFAttributes::CompareItem → AccessViolation 崩溃
    ///   正解：用 30 个占位方法把 IMFAttributes 的槽位铺平，再接 IMFSample 自己的方法。
    ///   （IMFAttributes 有 30 个方法，顺序与 mfobjects.h 一致）
    /// </summary>
    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSample
    {
        // ===== IMFAttributes 槽位占位（30 个，永不调用，只为占位对齐）=====
        [PreserveSig] int _a01_GetItem();        [PreserveSig] int _a02_GetItemType();
        [PreserveSig] int _a03_CompareItem();    [PreserveSig] int _a04_Compare();
        [PreserveSig] int _a05_GetUINT32();      [PreserveSig] int _a06_GetUINT64();
        [PreserveSig] int _a07_GetDouble();      [PreserveSig] int _a08_GetGUID();
        [PreserveSig] int _a09_GetStringLength();[PreserveSig] int _a10_GetString();
        [PreserveSig] int _a11_GetAllocString(); [PreserveSig] int _a12_GetBlobSize();
        [PreserveSig] int _a13_GetBlob();        [PreserveSig] int _a14_GetAllocBlob();
        [PreserveSig] int _a15_GetUnknown();     [PreserveSig] int _a16_SetItem();
        [PreserveSig] int _a17_DeleteItem();     [PreserveSig] int _a18_DeleteAllItems();
        [PreserveSig] int _a19_SetUINT32();      [PreserveSig] int _a20_SetUINT64();
        [PreserveSig] int _a21_SetDouble();      [PreserveSig] int _a22_SetGUID();
        [PreserveSig] int _a23_SetString();      [PreserveSig] int _a24_SetBlob();
        [PreserveSig] int _a25_SetUnknown();     [PreserveSig] int _a26_LockStore();
        [PreserveSig] int _a27_UnlockStore();    [PreserveSig] int _a28_GetCount();
        [PreserveSig] int _a29_GetItemByIndex(); [PreserveSig] int _a30_CopyAllItems();

        // ===== IMFSample 自己的 14 个方法 =====
        [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
        [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
        [PreserveSig] int GetSampleTime(out long phnsSampleTime);
        [PreserveSig] int SetSampleTime(long hnsSampleTime);
        [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
        [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
        [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
        [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
        [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
        [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
        [PreserveSig] int RemoveAllBuffers();
        [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
        [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);
    }

    [ComImport, Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(uint dwStreamIndex, out int pfSelected);
        [PreserveSig] int SetStreamSelection(uint dwStreamIndex, int fSelected);
        [PreserveSig] int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int GetCurrentMediaType(uint dwStreamIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int SetCurrentMediaType(uint dwStreamIndex, IntPtr pdwReserved, IMFMediaType pMediaType);
        [PreserveSig] int SetCurrentPosition(ref Guid guidTimeFormat, ref PROPVARIANT varPosition);
        [PreserveSig] int ReadSample(uint dwStreamIndex, uint dwControlFlags,
                                     out uint pdwActualStreamIndex, out uint pdwStreamFlags,
                                     out long pllTimestamp, out IMFSample ppSample);
        [PreserveSig] int Flush(uint dwStreamIndex);
        [PreserveSig] int GetServiceForStream(uint dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
        [PreserveSig] int GetPresentationAttribute(uint dwStreamIndex, ref Guid guidAttribute, IntPtr pvarAttribute);
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public long hVal;
    }

    #endregion

    /// <summary>Media Foundation 视频解码器：mp4 → Bitmap（按目标尺寸输出）</summary>
    public class MfDecoder : IDisposable
    {
        // ---- GUID ----
        static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        static readonly Guid MF_MT_INTERLACE_MODE = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        static readonly Guid MF_MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        static readonly Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        static readonly Guid MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING =
            new Guid("0f81da2c-b537-4672-a8b2-a681b17307a3");
        // 旧版属性：明确支持 YUV→RGB-32 转换 + 反交错（软件实现，稳）
        static readonly Guid MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING =
            new Guid("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");

        const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
        const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
        const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;
        const uint MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED = 0x00000020;
        const int MF_VERSION = 0x00020070;
        const ushort VT_I8 = 20;

        [DllImport("mfplat.dll")] static extern int MFStartup(int Version, int dwFlags);
        [DllImport("mfplat.dll")] static extern int MFShutdown();
        [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IMFMediaType ppMFType);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        static extern int MFCreateSourceReaderFromURL(string pwszURL, IMFAttributes pAttributes,
                                                      out IMFSourceReader ppSourceReader);
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr count);

        static bool _mfUp = false;
        static readonly object _mfLock = new object();

        IMFSourceReader _reader;
        public string FilePath = "";
        public int Width, Height;           // 解码输出尺寸（>= 屏尺寸，保持源比例，无黑边）
        /// <summary>从解码帧里裁出屏尺寸的矩形（居中，cover 语义）</summary>
        public System.Drawing.Rectangle CoverSrc = System.Drawing.Rectangle.Empty;
        public double Fps = 25;
        public bool Failed = false;
        public string LastError = "";

        public static Action<string> LogHook;

        bool _loggedBufInfo = false, _loggedBufInfo2 = false, _loggedBufInfo3 = false, _loggedBufInfo4 = false;
        /// <summary>取缓冲策略 0=ByIndex 1=Contiguous 2=both</summary>
        public static int BufMode = 2;

        static void L(string s) { if (LogHook != null) try { LogHook("[MF] " + s); } catch { } }
        static string Hx(int hr) { return "0x" + hr.ToString("X8"); }

        static bool EnsureMf()
        {
            lock (_mfLock)
            {
                if (_mfUp) return true;
                int hr = MFStartup(MF_VERSION, 0);
                if (hr != 0) { L("MFStartup FAILED hr=" + Hx(hr)); return false; }
                _mfUp = true;
                L("MFStartup OK");
                return true;
            }
        }

        /// <summary>打开视频，输出尺寸指定为 wantW×wantH（0 表示用原始尺寸）</summary>
        public bool Open(string path, int wantW, int wantH) { return Open(path, wantW, wantH, 1); }

        /// <summary>attrsMode: 0=不加属性 1=advanced 2=old 3=both</summary>
        public bool Open(string path, int wantW, int wantH, int attrsMode)
        {
            FilePath = path;
            if (!EnsureMf()) { Failed = true; LastError = "MFStartup failed"; return false; }
            if (!System.IO.File.Exists(path)) { Failed = true; LastError = "file not found: " + path; L(LastError); return false; }

            try
            {
                IMFAttributes attrs;
                int hr = MFCreateAttributes(out attrs, 4);
                if (hr != 0) { Fail("MFCreateAttributes", hr); return false; }

                // ★ 双保险：先进视频处理（缩放+色彩转换）+ 旧版处理（YUV→RGB32）
                if ((attrsMode & 1) != 0)
                {
                    Guid kAdv = MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING;
                    L("set advanced hr=" + Hx(attrs.SetUINT32(ref kAdv, 1)));
                }
                if ((attrsMode & 2) != 0)
                {
                    Guid kOld = MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING;
                    L("set old hr=" + Hx(attrs.SetUINT32(ref kOld, 1)));
                }

                IMFSourceReader rd;
                hr = MFCreateSourceReaderFromURL(path, attrs, out rd);
                if (hr != 0) { Fail("MFCreateSourceReaderFromURL", hr); return false; }
                _reader = rd;

                // 只选视频流，音频不解码（省 CPU）
                rd.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, 0);
                rd.SetStreamSelection(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 1);

                // 先取原始尺寸
                IMFMediaType native;
                hr = rd.GetNativeMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out native);
                ulong packed = 0;
                if (hr == 0 && native != null)
                {
                    Guid kSize = MF_MT_FRAME_SIZE;
                    native.GetUINT64(ref kSize, out packed);
                }
                int natW = (int)(packed >> 32), natH = (int)(packed & 0xFFFFFFFF);
                if (natW <= 0 || natH <= 0) { natW = 1920; natH = 1080; }

                // ★ 目标尺寸：按 cover 语义算（保持源比例，铺满屏，不留黑边）
                int scrW = wantW > 0 ? wantW : natW;
                int scrH = wantH > 0 ? wantH : natH;
                int tw = natW, th = natH;
                if (wantW > 0 && wantH > 0)
                {
                    double srcAR = (double)natW / natH;
                    double dstAR = (double)scrW / scrH;
                    if (srcAR > dstAR) { th = scrH; tw = (int)Math.Round(scrH * srcAR); }
                    else { tw = scrW; th = (int)Math.Round(scrW / srcAR); }
                    if (tw < scrW) { tw = scrW; th = (int)Math.Round(tw / srcAR); }
                    if (th < scrH) { th = scrH; tw = (int)Math.Round(th * srcAR); }
                    tw &= ~1; th &= ~1;   // 偶数
                    int cx = (tw - scrW) / 2, cy = (th - scrH) / 2;
                    if (cx < 0) cx = 0;
                    if (cy < 0) cy = 0;
                    CoverSrc = new System.Drawing.Rectangle(cx, cy, scrW, scrH);
                }
                else
                {
                    CoverSrc = new System.Drawing.Rectangle(0, 0, natW, natH);
                }

                // 设置输出类型 RGB32 + 目标尺寸
                IMFMediaType mt;
                hr = MFCreateMediaType(out mt);
                if (hr != 0) { Fail("MFCreateMediaType", hr); return false; }
                Guid kMajor = MF_MT_MAJOR_TYPE, kSub = MF_MT_SUBTYPE;
                Guid vVideo = MFMediaType_Video, vRgb32 = MFVideoFormat_RGB32;
                mt.SetGUID(ref kMajor, ref vVideo);
                mt.SetGUID(ref kSub, ref vRgb32);
                Guid kSizeG = MF_MT_FRAME_SIZE;
                mt.SetUINT64(ref kSizeG, ((ulong)(uint)tw << 32) | (uint)th);
                Guid kIl = MF_MT_INTERLACE_MODE;
                mt.SetUINT32(ref kIl, 2);   // Progressive

                hr = rd.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, mt);
                if (hr != 0)
                {
                    L("SetCurrentMediaType(scale) failed hr=" + Hx(hr) + " → 退回原始尺寸 " + natW + "x" + natH);
                    // 退回：只要 RGB32，不指定尺寸
                    IMFMediaType mt2;
                    MFCreateMediaType(out mt2);
                    mt2.SetGUID(ref kMajor, ref vVideo);
                    mt2.SetGUID(ref kSub, ref vRgb32);
                    hr = rd.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, mt2);
                    if (hr != 0) { Fail("SetCurrentMediaType(rgb32)", hr); return false; }
                    tw = natW; th = natH;
                }

                // 读当前类型的实际尺寸
                IMFMediaType cur;
                hr = rd.GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, out cur);
                if (hr == 0 && cur != null)
                {
                    ulong p2 = 0;
                    Guid kS = MF_MT_FRAME_SIZE;
                    cur.GetUINT64(ref kS, out p2);
                    int cw = (int)(p2 >> 32), ch = (int)(p2 & 0xFFFFFFFF);
                    if (cw > 0 && ch > 0) { tw = cw; th = ch; }
                    ulong pfr = 0;
                    Guid kFr = MF_MT_FRAME_RATE;
                    if (cur.GetUINT64(ref kFr, out pfr) == 0 && pfr != 0)
                    {
                        double num = pfr >> 32, den = pfr & 0xFFFFFFFF;
                        if (den > 0) Fps = num / den;
                    }
                }

                Width = tw; Height = th;
                L("opened " + System.IO.Path.GetFileName(path) + " native=" + natW + "x" + natH
                  + " decode=" + tw + "x" + th + " cover=" + CoverSrc.X + "," + CoverSrc.Y
                  + "," + CoverSrc.Width + "x" + CoverSrc.Height + " fps=" + Fps.ToString("F2"));
                return true;
            }
            catch (Exception ex)
            {
                Failed = true; LastError = ex.Message;
                L("Open exception: " + ex.Message);
                return false;
            }
        }

        void Fail(string what, int hr)
        {
            Failed = true;
            LastError = what + " " + Hx(hr);
            L("FAILED " + LastError);
        }

        /// <summary>调试用：只执行 ReadSample 返回 sample（不取 buffer）</summary>
        public IMFSample DebugReadSample()
        {
            if (_reader == null) { L("DebugReadSample: reader null"); return null; }
            for (int guard = 0; guard < 10; guard++)
            {
                uint ai = 0, fl = 0; long ts = 0;
                IMFSample s;
                int hr = _reader.ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out ai, out fl, out ts, out s);
                if (hr != 0) { L("ReadSample hr=0x" + Hx(hr)); return null; }
                if ((fl & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    PROPVARIANT pv = new PROPVARIANT(); pv.vt = VT_I8; pv.hVal = 0;
                    Guid tf = Guid.Empty;
                    _reader.SetCurrentPosition(ref tf, ref pv);
                    continue;
                }
                if (s != null) return s;
            }
            L("DebugReadSample: no sample after 10 tries");
            return null;
        }

        /// <summary>读下一帧并直接写进调用方的 DIB 内存（零 Bitmap 分配，最快路径）</summary>
        public bool ReadInto(IntPtr dstBits, int dstStride)
        {
            if (_reader == null || Failed) return false;
            IMFSample sample = null;
            IMFMediaBuffer buf = null;
            try
            {
                for (int guard = 0; guard < 8; guard++)
                {
                    uint actualIdx = 0, flags = 0;
                    long ts = 0;
                    int hr = _reader.ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0,
                                                out actualIdx, out flags, out ts, out sample);
                    if (hr != 0) { L("ReadSample hr=" + Hx(hr)); return false; }
                    if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                    {
                        PROPVARIANT pv = new PROPVARIANT(); pv.vt = VT_I8; pv.hVal = 0;
                        Guid tf = Guid.Empty;
                        _reader.SetCurrentPosition(ref tf, ref pv);
                        if (sample != null) { try { Marshal.ReleaseComObject(sample); } catch { } sample = null; }
                        continue;
                    }
                    if ((flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) != 0)
                    {
                        if (sample != null) { try { Marshal.ReleaseComObject(sample); } catch { } sample = null; }
                        continue;
                    }
                    if (sample != null) break;
                }
                if (sample == null) return false;

                int hr2 = sample.GetBufferByIndex(0, out buf);
                if (buf == null) hr2 = sample.ConvertToContiguousBuffer(out buf);
                if (buf == null) { L("NO BUFFER hr=" + Hx(hr2)); return false; }

                IntPtr pScan0; uint maxLen = 0, curLen = 0;
                hr2 = buf.Lock(out pScan0, out maxLen, out curLen);
                if (hr2 != 0) { L("buffer.Lock hr=" + Hx(hr2)); return false; }
                try
                {
                    int w = Width, h = Height;
                    int rowBytes = w * 4;
                    int stride = (int)(curLen / (uint)h);
                    if (stride < rowBytes) stride = rowBytes;
                    if (curLen < (uint)(rowBytes * h)) { L("buffer too small"); return false; }

                    // ★ MF 输出 top-down，直接逐行拷进 DIB
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr src = new IntPtr(pScan0.ToInt64() + (long)y * stride);
                        IntPtr dst = new IntPtr(dstBits.ToInt64() + (long)y * dstStride);
                        CopyMemory(dst, src, (UIntPtr)(uint)rowBytes);
                    }
                    return true;
                }
                finally { buf.Unlock(); }
            }
            catch (Exception ex) { L("ReadInto exception: " + ex.Message); return false; }
            finally
            {
                if (buf != null) { try { Marshal.ReleaseComObject(buf); } catch { } buf = null; }
                if (sample != null) { try { Marshal.ReleaseComObject(sample); } catch { } sample = null; }
            }
        }

        public void Dispose()
        {
            try { if (_reader != null) { Marshal.ReleaseComObject(_reader); _reader = null; } } catch { }
        }
    }
}
