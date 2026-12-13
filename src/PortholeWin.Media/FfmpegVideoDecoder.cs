using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace PortholeWin.Media;

/// <summary>
/// Minimal H.264 decoder on top of libavcodec, preferring D3D11VA hardware decoding and
/// falling back to software when the GPU or driver cannot provide it.
/// </summary>
/// <remarks>
/// Deliberately does <b>not</b> use libavformat: scrcpy already gives us framed Annex-B
/// access units, so we feed packets straight to the decoder. That keeps latency low and
/// avoids the demuxer's buffering.
/// </remarks>
public sealed unsafe class FfmpegVideoDecoder : IDisposable
{
    private AVCodecContext* _codecContext;
    private SwsContext* _swsContext;
    private AVFrame* _frame;
    private AVFrame* _softwareFrame;
    private AVPacket* _packet;
    private int _width;
    private int _height;
    private bool _disposed;

    // Values from libavcodec/avcodec.h and libswscale/swscale.h. FFmpeg.AutoGen 8.1.0 does
    // not surface these two as constants, so they are spelled out with a comment instead of
    // guessing a generated enum name.
    private const int HwConfigMethodDeviceContext = 0x0001; // AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX
    private const int SwsBilinear = 0x0004;                 // SWS_BILINEAR

    public string CodecName { get; }
    public bool IsHardware { get; }

    private FfmpegVideoDecoder(string codecName, bool hardware)
    {
        CodecName = codecName;
        IsHardware = hardware;
    }

    /// <summary>
    /// Creates a decoder. <paramref name="ffmpegRoot"/> is the directory holding
    /// avcodec-*.dll / avutil-*.dll / swscale-*.dll.
    /// </summary>
    public static bool TryCreate(
        bool preferHardware,
        string? ffmpegRoot,
        out FfmpegVideoDecoder? decoder,
        out string error)
    {
        decoder = null;
        error = string.Empty;

        try
        {
            if (!string.IsNullOrEmpty(ffmpegRoot))
            {
                ffmpeg.RootPath = ffmpegRoot;
            }

            AVCodec* codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_H264);
            if (codec == null)
            {
                error = "libavcodec has no h264 decoder";
                return false;
            }

            if (preferHardware)
            {
                var hw = TryOpen(codec, hardware: true, out string hwError);
                if (hw != null)
                {
                    decoder = hw;
                    return true;
                }

                error = $"hardware unavailable ({hwError}); ";
            }

            var sw = TryOpen(codec, hardware: false, out string swError);
            if (sw == null)
            {
                error += $"software failed ({swError})";
                return false;
            }

            decoder = sw;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return false;
        }
    }

    private static FfmpegVideoDecoder? TryOpen(AVCodec* codec, bool hardware, out string error)
    {
        error = string.Empty;
        AVCodecContext* ctx = ffmpeg.avcodec_alloc_context3(codec);
        if (ctx == null)
        {
            error = "avcodec_alloc_context3 failed";
            return null;
        }

        AVBufferRef* deviceRef = null;
        try
        {
            if (hardware)
            {
                // D3D11VA is the only Windows hardware path FFmpeg supports for h264 here.
                AVPixelFormat hwPix = FindHwPixelFormat(codec, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
                if (hwPix == AVPixelFormat.AV_PIX_FMT_NONE)
                {
                    error = "no d3d11va hw config";
                    return null;
                }

                int rc = ffmpeg.av_hwdevice_ctx_create(
                    &deviceRef, AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA, null, null, 0);
                if (rc < 0)
                {
                    error = $"av_hwdevice_ctx_create: {FfmpegError(rc)}";
                    return null;
                }

                ctx->hw_device_ctx = ffmpeg.av_buffer_ref(deviceRef);
                ctx->pix_fmt = hwPix;
            }

            int open = ffmpeg.avcodec_open2(ctx, codec, null);
            if (open < 0)
            {
                error = $"avcodec_open2: {FfmpegError(open)}";
                ffmpeg.avcodec_free_context(&ctx);
                return null;
            }

            var decoder = new FfmpegVideoDecoder(
                Marshal.PtrToStringAnsi((IntPtr)codec->name) ?? "h264",
                hardware)
            {
                _codecContext = ctx,
                _frame = ffmpeg.av_frame_alloc(),
                _packet = ffmpeg.av_packet_alloc(),
            };

            if (decoder._frame == null || decoder._packet == null)
            {
                error = "av_frame_alloc/av_packet_alloc failed";
                decoder.Dispose();
                return null;
            }

            return decoder;
        }
        finally
        {
            if (deviceRef != null)
            {
                ffmpeg.av_buffer_unref(&deviceRef);
            }
        }
    }

    private static AVPixelFormat FindHwPixelFormat(AVCodec* codec, AVHWDeviceType deviceType)
    {
        for (int i = 0; ; i++)
        {
            AVCodecHWConfig* config = ffmpeg.avcodec_get_hw_config(codec, i);
            if (config == null)
            {
                return AVPixelFormat.AV_PIX_FMT_NONE;
            }

            if ((config->methods & HwConfigMethodDeviceContext) != 0 &&
                config->device_type == deviceType)
            {
                return config->pix_fmt;
            }
        }
    }

    /// <summary>
    /// Feeds one Annex-B access unit. Zero or more frames come back (B-frames can delay
    /// output, though scrcpy's baseline profile rarely does).
    /// </summary>
    public List<DecodedFrame> Decode(ReadOnlySpan<byte> annexB, long ptsMicroseconds = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var frames = new List<DecodedFrame>(1);

        fixed (byte* data = annexB)
        {
            _packet->data = data;
            _packet->size = annexB.Length;
            _packet->pts = ptsMicroseconds;

            int rc = ffmpeg.avcodec_send_packet(_codecContext, _packet);
            if (rc < 0 && rc != ffmpeg.AVERROR(ffmpeg.EAGAIN))
            {
                throw new InvalidOperationException($"avcodec_send_packet: {FfmpegError(rc)}");
            }
        }

        Drain(frames, ptsMicroseconds);
        return frames;
    }

    /// <summary>Flushes buffered frames at end of stream.</summary>
    public List<DecodedFrame> Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var frames = new List<DecodedFrame>();
        ffmpeg.avcodec_send_packet(_codecContext, null);
        Drain(frames, 0);
        return frames;
    }

    private void Drain(List<DecodedFrame> frames, long fallbackPts)
    {
        while (true)
        {
            int rc = ffmpeg.avcodec_receive_frame(_codecContext, _frame);
            if (rc == ffmpeg.AVERROR(ffmpeg.EAGAIN) || rc == ffmpeg.AVERROR_EOF)
            {
                return;
            }

            if (rc < 0)
            {
                throw new InvalidOperationException($"avcodec_receive_frame: {FfmpegError(rc)}");
            }

            try
            {
                frames.Add(ConvertFrame(fallbackPts));
            }
            finally
            {
                ffmpeg.av_frame_unref(_frame);
            }
        }
    }

    private DecodedFrame ConvertFrame(long fallbackPts)
    {
        AVFrame* source = _frame;

        // Hardware frames live in a D3D11 texture; copy them back to system memory (NV12).
        if (_frame->format == (int)AVPixelFormat.AV_PIX_FMT_D3D11)
        {
            if (_softwareFrame == null)
            {
                _softwareFrame = ffmpeg.av_frame_alloc();
            }

            if (_softwareFrame == null)
            {
                throw new OutOfMemoryException("av_frame_alloc failed");
            }

            ffmpeg.av_frame_unref(_softwareFrame);
            int rc = ffmpeg.av_hwframe_transfer_data(_softwareFrame, _frame, 0);
            if (rc < 0)
            {
                throw new InvalidOperationException($"av_hwframe_transfer_data: {FfmpegError(rc)}");
            }

            ffmpeg.av_frame_copy_props(_softwareFrame, _frame);
            source = _softwareFrame;
        }

        int width = source->width;
        int height = source->height;
        if (width <= 0 || height <= 0)
        {
            throw new InvalidDataException($"decoded frame has invalid size {width}x{height}");
        }

        _width = width;
        _height = height;

        var srcFormat = (AVPixelFormat)source->format;
        if (_swsContext == null)
        {
            _swsContext = ffmpeg.sws_getContext(
                width, height, srcFormat,
                width, height, AVPixelFormat.AV_PIX_FMT_BGRA,
                SwsBilinear, null, null, null);

            if (_swsContext == null)
            {
                throw new InvalidOperationException($"sws_getContext failed for {srcFormat}");
            }
        }

        var bgra = new byte[width * height * 4];
        fixed (byte* destination = bgra)
        {
            byte*[] srcData = { source->data[0], source->data[1], source->data[2], source->data[3] };
            int[] srcStride = { source->linesize[0], source->linesize[1], source->linesize[2], source->linesize[3] };
            byte*[] dstData = { destination, null, null, null };
            int[] dstStride = { width * 4, 0, 0, 0 };

            int scaled = ffmpeg.sws_scale(
                _swsContext, srcData, srcStride, 0, height, dstData, dstStride);

            if (scaled != height)
            {
                throw new InvalidOperationException($"sws_scale produced {scaled}/{height} rows");
            }
        }

        long pts = source->pts;
        if (pts == ffmpeg.AV_NOPTS_VALUE)
        {
            pts = fallbackPts;
        }

        return new DecodedFrame(width, height, bgra, pts);
    }

    private static string FfmpegError(int code)
    {
        const int bufferSize = 512;
        byte* buffer = stackalloc byte[bufferSize];
        ffmpeg.av_strerror(code, buffer, (ulong)bufferSize);
        string message = Marshal.PtrToStringAnsi((IntPtr)buffer) ?? "unknown";
        return $"{message} ({code})";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        fixed (AVCodecContext** ctx = &_codecContext)
        {
            ffmpeg.avcodec_free_context(ctx);
        }

        fixed (AVFrame** frame = &_frame)
        {
            ffmpeg.av_frame_free(frame);
        }

        fixed (AVFrame** frame = &_softwareFrame)
        {
            ffmpeg.av_frame_free(frame);
        }

        fixed (AVPacket** packet = &_packet)
        {
            ffmpeg.av_packet_free(packet);
        }

        fixed (SwsContext** sws = &_swsContext)
        {
            ffmpeg.sws_freeContext(*sws);
            *sws = null;
        }
    }
}
