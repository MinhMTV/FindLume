using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Tokenizers.HuggingFace.Tokenizer;
using System.Security.Cryptography;

namespace Findlume.Core;

public interface IEmbeddingProvider
{
    string Revision { get; }
    float[] Embed(string text, bool query);
    IEnumerable<string> Split(string text, int maxTokens) => [text];
}

// One sequence per call. No padding, so every token participates in mean pooling.
public sealed class E5 : IEmbeddingProvider, IDisposable
{
    public string Revision => "intfloat/multilingual-e5-small@614241f622f53c4eeff9890bdc4f31cfecc418b3";
    readonly InferenceSession session;
    readonly Tokenizer tokenizer;
    readonly object gate = new();

    static string Verify(string file, string sha)
    {
        using var stream = File.OpenRead(file);
        if (!Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(sha))
            throw new InvalidDataException("Model checksum mismatch.");
        return file;
    }
    public E5(string folder)
    {
        var model = Verify(Path.Combine(folder,"model.onnx"), "ca456c06b3a9505ddfd9131408916dd79290368331e7d76bb621f1cba6bc8665");
        var tokens = Verify(Path.Combine(folder,"tokenizer.json"), "0b44a9d7b51c3c62626640cda0e2c2f70fdacdc25bbbd68038369d14ebdf4c39");
        using var options = new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 };
        session = new InferenceSession(model,options);
        tokenizer = Tokenizer.FromFile(tokens);
    }

    public float[] Embed(string text, bool query)
    {
        lock (gate)
        {
            var ids = tokenizer.Encode((query ? "query: " : "passage: ") + text,true)
                .First().Ids.Select(x=>(long)x).ToArray();
            if(ids.Length>512) throw new ArgumentException("Text exceeds the E5 512-token input limit.",nameof(text));
            ids[^1] = 2; // XLM-R end of sequence
            var inputs = session.InputMetadata.Keys.Select(name =>
                NamedOnnxValue.CreateFromTensor(name, new DenseTensor<long>(name switch {
                    "input_ids" => ids,
                    "attention_mask" => Enumerable.Repeat(1L,ids.Length).ToArray(),
                    "token_type_ids" => new long[ids.Length],
                    _ => throw new InvalidDataException("Unexpected ONNX input")
                }, [1,ids.Length]))).ToList();
            using var output = session.Run(inputs);
            var states = output.First().AsTensor<float>();
            if (states.Rank != 3 || states.Dimensions[2] != 384) throw new InvalidDataException();
            var vector = new float[384];
            for (int i=0; i<ids.Length; i++)
                for (int j=0; j<vector.Length; j++) vector[j] += states[0,i,j];
            var norm = MathF.Sqrt(vector.Sum(x => x*x));
            if (!float.IsFinite(norm) || norm <= 0) throw new InvalidDataException();
            return vector.Select(x=>x/norm).ToArray();
        }
    }

    public IEnumerable<string> Split(string text,int maxTokens)
    {
        if(maxTokens<16 || maxTokens>512) throw new ArgumentOutOfRangeException(nameof(maxTokens));
        lock(gate)
        {
        var result=new List<string>();
        int start=0;
        while(start<text.Length)
        {
            int Count(int from,int to)=>tokenizer.Encode("passage: "+text[from..to],true).First().Ids.Count;
            if(Count(start,text.Length)<=maxTokens)
            {
                var tail=text[start..].Trim();
                if(tail.Length>0)result.Add(tail);
                break;
            }

            int low=start+1,high=text.Length,best=start;
            while(low<=high)
            {
                int middle=low+(high-low)/2;
                if(Count(start,middle)<=maxTokens){best=middle;low=middle+1;}
                else high=middle-1;
            }
            if(best<=start) throw new InvalidDataException("A single character exceeds the E5 token budget.");
            var boundary=text.LastIndexOfAny([' ','\t','\r','\n'],best-1,best-start);
            if(boundary>start+(best-start)*3/4) best=boundary+1;
            var part=text[start..best].Trim();
            if(part.Length>0)result.Add(part);
            if(best>=text.Length)break;

            low=start+1;high=best;var overlap=best;
            while(low<=high)
            {
                int middle=low+(high-low)/2;
                if(Count(middle,best)<=72){overlap=middle;high=middle-1;}
                else low=middle+1;
            }
            start=Math.Max(start+1,overlap);
        }
        return result;
        }
    }

    public void Dispose() { session.Dispose(); tokenizer.Dispose(); }
}
