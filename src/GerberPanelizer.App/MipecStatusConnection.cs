using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using GerberPanelizer.Core.Machines.Mipec;

namespace GerberPanelizer.App;

internal static class MipecStatusConnection
{
    private const int ReplyTimeoutMs = 1000;

    public static Task MonitorAsync(string name, IProgress<MipecRecordedStatus> progress, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var port = new SerialPort(name, 1_250_000, Parity.None, 8, StopBits.One)
            {
                Handshake = Handshake.None,
                DtrEnable = false,
                RtsEnable = false,
                ReadTimeout = ReplyTimeoutMs,
                WriteTimeout = ReplyTimeoutMs,
            };
            port.Open();
            while (true)
            {
                progress.Report(MipecStatusReader.Read(Exchange));
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }

            byte[] Exchange(ReadOnlyMemory<byte> request)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (port.BytesToRead != 0)
                    throw new InvalidDataException("Unexpected bytes before the MIPEC status query.");
                var bytes = request.ToArray();
                port.Write(bytes, 0, bytes.Length);
                var reply = new byte[MipecStatusParser.ReplyLength];
                var deadline = Stopwatch.StartNew();
                var received = 0;
                while (received < reply.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var remainingMs = ReplyTimeoutMs - (int)deadline.ElapsedMilliseconds;
                    if (remainingMs <= 0) throw new TimeoutException("MIPEC status reply timed out.");

                    var available = port.BytesToRead;
                    if (available == 0)
                    {
                        cancellationToken.WaitHandle.WaitOne(10);
                        continue;
                    }
                    if (available > reply.Length - received)
                        throw new InvalidDataException("MIPEC status reply is too long.");
                    port.ReadTimeout = remainingMs;
                    received += port.Read(reply, received, available);
                }
                return reply;
            }
        }, cancellationToken);
}
