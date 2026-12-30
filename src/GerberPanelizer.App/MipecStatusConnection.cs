using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using GerberPanelizer.Core.Machines.Mipec;

namespace GerberPanelizer.App;

internal sealed record MipecWireEvent(string Direction, byte Command, byte? Selector, string Hex, int Length,
    string? Details = null);

internal static class MipecStatusConnection
{
    private const int ReplyTimeoutMs = 1000;
    private static readonly byte[] IdentifyRequest = MipecFrameCodec.Encode(new(0x0A, null, ReadOnlyMemory<byte>.Empty));
    private static readonly int[] BaudRates = [1_250_000, 115_200];

    public static Task MonitorAsync(string name, IProgress<MipecRecordedStatus> progress,
        IProgress<MipecWireEvent> wire, Func<bool> readDiagnostics, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            var session = Guid.NewGuid().ToString("N");
            try
            {
                using var port = OpenController();
                MipecRecordedStatus? previous = null;
                while (true)
                {
                    var sample = MipecStatusReader.Read(request =>
                        Exchange(port, request, MipecStatusParser.ReplyLength));
                    if (previous is null || previous.StateCode != sample.StateCode ||
                        previous.CoverCode != sample.CoverCode || previous.InputBitmap != sample.InputBitmap ||
                        previous.OutputBitmap != sample.OutputBitmap)
                    {
                        AppLog.Information($"MIPEC session={session} port={name} status={sample.State} code={sample.StateCode} " +
                            $"vector={sample.VectorIndex} cover=0x{sample.CoverCode:X2} in=0x{sample.InputBitmap:X2} out=0x{sample.OutputBitmap:X2}");
                    }
                    previous = sample;
                    progress.Report(sample);
                    if (readDiagnostics())
                    {
                        foreach (var readout in MipecLiveReadouts.All)
                            Exchange(port, readout.EncodeRequest(), readout.ReplyLength, readout.Selector, readout.DescribeReply);
                    }
                    await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                }
            }
            finally { AppLog.Information($"MIPEC session={session} port={name} closed."); }

            SerialPort OpenController()
            {
                foreach (var baudRate in BaudRates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var port = new SerialPort(name, baudRate, Parity.None, 8, StopBits.One)
                    {
                        Handshake = Handshake.None, DtrEnable = false, RtsEnable = false,
                        ReadTimeout = ReplyTimeoutMs, WriteTimeout = ReplyTimeoutMs,
                    };
                    var matched = false;
                    try
                    {
                        port.Open();
                        AppLog.Information($"MIPEC session={session} port={name} open baud={baudRate}.");
                        matched = MipecLiveReadouts.IsControllerSignature(Exchange(port, IdentifyRequest, 3));
                        if (matched) return port;
                    }
                    catch (Exception error) when (error is TimeoutException or InvalidDataException or IOException)
                    {
                        AppLog.Information($"MIPEC session={session} port={name} identification failed at {baudRate}: {error.Message}");
                    }
                    finally
                    {
                        if (!matched) port.Dispose();
                    }
                }
                throw new InvalidDataException("MIPEC controller signature was not received at either supported baud rate.");
            }

            byte[] Exchange(SerialPort port, ReadOnlyMemory<byte> request, int replyLength,
                byte? selector = null, DescribeReply? describe = null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var bytes = request.ToArray();
                var command = bytes[4];
                if (port.BytesToRead != 0)
                {
                    Record("RX", command, selector, DrainAvailable(port), "unexpected before TX");
                    throw new InvalidDataException("Unexpected bytes before the MIPEC request.");
                }
                try { port.Write(bytes, 0, bytes.Length); }
                catch
                {
                    Record("TX?", command, selector, bytes, "write failed; delivery unconfirmed");
                    throw;
                }
                Record("TX", command, selector, bytes);
                var reply = new byte[replyLength];
                var deadline = Stopwatch.StartNew();
                var received = 0;
                try
                {
                    while (received < reply.Length)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var remainingMs = ReplyTimeoutMs - (int)deadline.ElapsedMilliseconds;
                        if (remainingMs <= 0) throw new TimeoutException("MIPEC reply timed out.");
                        var available = port.BytesToRead;
                        if (available == 0)
                        {
                            cancellationToken.WaitHandle.WaitOne(10);
                            continue;
                        }
                        port.ReadTimeout = remainingMs;
                        received += port.Read(reply, received, Math.Min(available, reply.Length - received));
                    }
                }
                catch (Exception exception)
                {
                    Record("RX", command, selector, reply.AsSpan(0, received), $"incomplete: {exception.GetType().Name}");
                    throw;
                }
                Record("RX", command, selector, reply, describe is null ? null : describe(reply));
                if (port.BytesToRead != 0)
                {
                    Record("RX", command, selector, DrainAvailable(port), "unexpected after reply");
                    throw new InvalidDataException("MIPEC reply is too long.");
                }
                return reply;
            }

            void Record(string direction, byte command, byte? selector, ReadOnlySpan<byte> bytes, string? details = null)
            {
                var hex = Convert.ToHexString(bytes);
                AppLog.Information($"MIPEC session={session} port={name} {direction} cmd=0x{command:X2} selector={selector} len={bytes.Length} hex={hex} {details}");
                wire.Report(new(direction, command, selector, hex, bytes.Length, details));
            }
        }, cancellationToken);

    private delegate string DescribeReply(ReadOnlySpan<byte> reply);

    private static byte[] DrainAvailable(SerialPort port)
    {
        var buffer = new byte[Math.Min(port.BytesToRead, 256)];
        var length = buffer.Length == 0 ? 0 : port.Read(buffer, 0, buffer.Length);
        return buffer.AsSpan(0, length).ToArray();
    }
}