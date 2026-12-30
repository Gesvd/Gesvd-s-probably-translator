using System;
using System.Collections.Generic;

namespace UnityEngine.Networking
{
    public sealed class UnityWebRequest(string url, string method) : IDisposable
    {
        public const string kHttpVerbPOST = "POST";
        public enum Result { InProgress, Success, ConnectionError, ProtocolError, DataProcessingError }
        public static Action<UnityWebRequest> OnSend;
        public string url { get; } = url;
        public string method { get; } = method;
        public int timeout { get; set; }
        public int redirectLimit { get; set; }
        public bool disposeUploadHandlerOnDispose { get; set; }
        public bool disposeDownloadHandlerOnDispose { get; set; }
        public UploadHandlerRaw uploadHandler { get; set; }
        public DownloadHandlerBuffer downloadHandler { get; set; }
        public Result result { get; set; }
        public long responseCode { get; set; }
        public string error => "test request failed";
        public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void SetRequestHeader(string name, string value) => Headers[name] = value;
        public UnityWebRequestAsyncOperation SendWebRequest()
        {
            OnSend?.Invoke(this);
            return new UnityWebRequestAsyncOperation();
        }
        public void Abort() => result = Result.ConnectionError;
        public void Dispose() { }
    }

    public sealed class UnityWebRequestAsyncOperation;

    public sealed class UploadHandlerRaw(byte[] data)
    {
        public byte[] data { get; } = data;
        public string contentType { get; set; }
    }

    public sealed class DownloadHandlerBuffer
    {
        public string text { get; set; }
    }
}
