using System.Diagnostics;

namespace VinylStudio;

// Only the editor's existing PNG/JPEG asset types cross into the project.
internal sealed record ImageImport(string Name,byte[] Bytes,int Width,int Height)
{
    internal const int MaxSide=2048,SourceSide=8192;
    internal static bool ValidSize(long w,long h)=>w>0&&h>0&&w<=SourceSide&&h<=SourceSide&&w*h<=26_000_000;
    const string Common="*.png;*.jpg;*.jpeg;*.jfif;*.webp;*.avif;*.heic;*.heif;*.gif;*.apng;*.bmp;*.dib;*.tif;*.tiff;*.svg;*.svgz;*.ico;*.cur;"
        +"*.psd;*.psb;*.tga;*.dds;*.xcf;*.ora;*.kra;*.qoi;*.jxl;*.jp2;*.j2k;*.jxr;*.wdp;*.exr;*.hdr;*.pcx;*.pbm;*.pgm;*.ppm;*.pnm;*.pam;"
        +"*.wbmp;*.xpm;*.xbm;*.ase;*.aseprite;*.dng;*.cr2;*.cr3;*.nef;*.arw;*.orf;*.rw2;*.raf";
    internal static string Filter=>T("Изображения","Images")+"|"+Common+"|"+T("Все файлы","All files")+"|*.*";

    internal static Task<ImageImport> Read(string file)=>Task.Run(async ()=>{
        byte[] source;
        using(var stream=File.OpenRead(file)){
            long length=stream.Length;
            if(length>Design.ImageBytes)throw new InvalidDataException(T("Один файл может занимать до 20 МБ.","Each file can be up to 20 MB."));
            if(length==0)throw Invalid();
            source=new byte[(int)length];stream.ReadExactly(source);
        }
        byte[] result=await Decode(source,Path.GetExtension(file).TrimStart('.')).ConfigureAwait(false);
        var (w,h)=Sprite.ValidateImage(result);
        return new ImageImport(Path.GetFileNameWithoutExtension(file),result,w,h);
    });

    static InvalidDataException Invalid()=>new(T(
        "Не удалось прочитать изображение. Файл повреждён или его формат не поддерживается. Можно экспортировать его в PNG.",
        "Could not read the image. The file may be damaged or its format unsupported. Try exporting it as PNG."));

    // Keep native codecs out of the editor. No source path, game files or project data are needed.
    static async Task<byte[]> Decode(byte[] source,string extension)
    {
        var config=new ProcessStartInfo(Environment.ProcessPath!){
            WorkingDirectory=AppContext.BaseDirectory,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true
        };
        if(Path.GetFileNameWithoutExtension(config.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            config.ArgumentList.Add(typeof(App).Assembly.Location);
        config.ArgumentList.Add("--decode-artwork");
        config.ArgumentList.Add(extension.Length is >0 and <=10&&extension.All(char.IsAsciiLetterOrDigit)?extension:"unknown");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var scratch=Directory.CreateTempSubdirectory("VinylStudio-image-");
        config.Environment["TMP"]=config.Environment["TEMP"]=scratch.FullName;
        try{
            using var worker=Process.Start(config)??throw Invalid();
            using var kill=limit.Token.Register(()=>{
                try{worker.Kill();}
                catch(InvalidOperationException){}
                catch(System.ComponentModel.Win32Exception){}
            });
            try{
                await using(var input=worker.StandardInput.BaseStream){
                    await input.WriteAsync(source,limit.Token);
                }
                // The worker writes a bounded length-prefixed PNG, or zero to reuse the original bytes.
                var output=worker.StandardOutput.BaseStream;
                var header=new byte[4];
                int n=await output.ReadAtLeastAsync(header,4,false,limit.Token);
                int length=n==4?BitConverter.ToInt32(header):-1;
                byte[] result=source;
                if(length is >0 and <=Design.ImageBytes){
                    result=new byte[length];
                    await output.ReadExactlyAsync(result,limit.Token);
                }
                await worker.WaitForExitAsync(limit.Token);
                limit.Token.ThrowIfCancellationRequested();
                if(worker.ExitCode==ImageDecoder.TooLarge)throw new InvalidDataException(T(
                    "Максимум 26 Мп и 8192 пикселя по одной стороне.","Images can be up to 26 MP and 8192 pixels per side."));
                if(worker.ExitCode!=0||length is <0 or >Design.ImageBytes)throw Invalid();
                return result;
            }catch(Exception) when(limit.IsCancellationRequested){
                throw new InvalidDataException(T("Превышено время чтения изображения.","Image decoding timed out."));
            }catch(IOException){throw Invalid();}
            finally{
                if(!worker.HasExited){worker.Kill();await worker.WaitForExitAsync();}
            }
        }finally{
            try{scratch.Delete(true);}catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
