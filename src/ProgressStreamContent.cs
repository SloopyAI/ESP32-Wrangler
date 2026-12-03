using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace ESP32_Wrangler
{
    // --- PRO PROGRESS STREAM HELPER ---
    // This allows the standard HttpClient to report progress every 8KB while streaming
    public class ProgressStreamContent : HttpContent
    {
        private readonly Stream _fileStream;
        private readonly int _bufferSize;
        private readonly Action<long, long> _onProgress;

        public ProgressStreamContent(Stream fileStream, int bufferSize, Action<long, long> onProgress)
        {
            _fileStream = fileStream;
            _bufferSize = bufferSize;
            _onProgress = onProgress;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var buffer = new byte[_bufferSize];
            long totalBytes = _fileStream.Length;
            long sentBytes = 0;

            using (_fileStream)
            {
                while (true)
                {
                    int length = await _fileStream.ReadAsync(buffer, 0, buffer.Length);
                    if (length <= 0) break;

                    sentBytes += length;
                    await stream.WriteAsync(buffer, 0, length);
                    _onProgress(sentBytes, totalBytes);
                }
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _fileStream.Length;
            return true;
        }
    }
}
