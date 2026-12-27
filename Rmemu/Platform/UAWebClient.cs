using System;
using System.IO;
using System.Net.Http;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading.Tasks;
using System.Xml;

namespace Rmemu.Platform
{
    public sealed class UAWebClient : IDisposable
    {
        internal const int DictionarySizeLimit = 4 * 1024 * 1024;
        private readonly HttpClient client = new()
        {
            Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = DictionarySizeLimit
        };

        public UAWebClient()
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"Rmemu/{typeof(UAWebClient).Assembly.GetName().Version}");
        }

        // A transport or decoding failure must reach the caller with its reason intact.
        public async Task<string> GetWebStringAsync(string url)
        {
            byte[] data = await client.GetByteArrayAsync(url).ConfigureAwait(false);
            using var stream = new MemoryStream(data, writable: false);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd().ReplaceLineEndings(Environment.NewLine);
        }

        internal static bool IsValidText(string contents) => !string.IsNullOrWhiteSpace(contents)
            && !contents.Contains('\0') && Encoding.Unicode.GetByteCount(contents) + 2 <= DictionarySizeLimit;

        internal static bool WriteDownloadedText(string filePath, string contents, string expectedRoot = null)
        {
            if(!IsValidText(contents)) return false;
            if(string.Equals(Path.GetExtension(filePath), ".xml", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    using(var text = new StringReader(contents))
                    using(var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                    {
                        var document = new XmlDocument { XmlResolver = null };
                        document.Load(reader);
                        if(expectedRoot != null && document.DocumentElement?.Name != expectedRoot) return false;
                    }
                }
                catch(XmlException) { return false; }
            }
            string temporaryPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, contents, Encoding.Unicode);
                if(File.ReadAllText(temporaryPath, Encoding.Unicode) != contents) return false;
                File.Move(temporaryPath, filePath, true);
                return true;
            }
            finally
            {
                if(File.Exists(temporaryPath)) File.Delete(temporaryPath);
            }
        }

        public async Task<XmlDocument> GetWebJsonToXmlAsync(string url)
        {
            byte[] bytes = await client.GetByteArrayAsync(url).ConfigureAwait(false);
            using var reader = JsonReaderWriterFactory.CreateJsonReader(bytes, new XmlDictionaryReaderQuotas
            {
                MaxStringContentLength = DictionarySizeLimit, MaxArrayLength = DictionarySizeLimit
            });
            var document = new XmlDocument { XmlResolver = null };
            document.Load(reader);
            return document;
        }

        public void Dispose() => client.Dispose();
    }
}
