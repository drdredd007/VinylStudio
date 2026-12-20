using System.IO.Compression;
using System.Xml;
using ImageMagick;
using ImageMagick.Configuration;

namespace VinylStudio;

// Invoked only in a short-lived child process. The input is a byte stream, never a filename or URL.
internal static class ImageDecoder
{
    internal const int TooLarge=3;
    const int Invalid=2;
    const string Formats="PNG,JPG,JPEG,JPE,JFIF,APNG,PNG8,PNG24,PNG32,PNG48,PNG64,WEBP,AVIF,HEIC,HEIF,GIF,GIF87,BMP,BMP2,BMP3,DIB,TIFF,TIF,TIFF64,PTIF,ICO,ICON,CUR,SVG,RSVG,"
        +"PSD,PSB,XCF,TGA,ICB,VDA,VST,DDS,DXT1,DXT5,PCX,DCX,ASE,ASEPRITE,QOI,JXL,JP2,J2K,J2C,JPC,JPM,JPT,JNG,MNG,MPO,HDR,EXR,RGBE,PFM,PNM,PAM,PPM,PBM,PGM,PGX,WBMP,XPM,XBM,"
        +"FARBFELD,FF,SGI,RAS,FITS,PICT,PCT,SIXEL,DPX,CIN,RAW,DCRAW,DNG,CR2,CR3,CRW,NEF,NRW,ARW,ORF,RW2,RAF,PEF,SR2,SRF,SRW,ERF,MEF,X3F,3FR,IIQ,KDC,MRW";
    static readonly HashSet<string> Allowed=new(Formats.Split(','),StringComparer.OrdinalIgnoreCase);
    sealed class SizeException:Exception;

    static void Check(long w,long h){
        if(!ImageImport.ValidSize(w,h))throw new SizeException();
    }

    internal static int Run(string[] args)
    {
        if(args.Length!=2)return Invalid;
        try{
            using var input=Console.OpenStandardInput();
            var source=ReadLimited(input);
            var result=ConvertImage(source,args[1]);
            if(result.Length is 0 or >Design.ImageBytes)return Invalid;
            using var output=Console.OpenStandardOutput();
            bool original=ReferenceEquals(result,source);
            output.Write(BitConverter.GetBytes(original?0:result.Length));
            if(!original)output.Write(result);
            return 0;
        }catch(SizeException){return TooLarge;}
        catch(MagickResourceLimitErrorException){return TooLarge;}
        catch(Exception){return Invalid;}
    }

    static byte[] ReadLimited(Stream stream)
    {
        using var buffer=new MemoryStream();
        byte[] chunk=new byte[65536];
        int n;
        while((n=stream.Read(chunk))!=0){
            if(buffer.Length+n>Design.ImageBytes)throw new InvalidDataException();
            buffer.Write(chunk,0,n);
        }
        if(buffer.Length==0)throw new InvalidDataException();
        return buffer.ToArray();
    }

    static void Configure()
    {
        var config=ConfigurationFiles.Default;
        var scratch=Directory.CreateTempSubdirectory("codec-").FullName;
        // AVIF and some photo codecs use a temporary blob even for memory input.
        string readers="{"+Formats+"}";
        string pattern=System.Security.SecurityElement.Escape(scratch.Replace('\\','/'));
        config.Policy.Data=$$"""
        <policymap>
          <policy domain="delegate" rights="none" pattern="*"/>
          <policy domain="filter" rights="none" pattern="*"/>
          <policy domain="path" rights="none" pattern="*"/>
          <policy domain="path" rights="read|write" pattern="{{pattern}}/magick-*"/>
          <policy domain="coder" rights="none" pattern="*"/>
          <policy domain="coder" rights="read" pattern="{{readers}}"/>
          <policy domain="coder" rights="read|write" pattern="{PNG,PNG32}"/>
        </policymap>
        """;
        config.Delegates.Data="<delegatemap/>";
        MagickNET.Initialize(config,scratch);
        MagickNET.SetTempDirectory(scratch);
        ResourceLimits.Width=ResourceLimits.Height=ImageImport.SourceSide;
        ResourceLimits.Memory=256UL<<20;
        ResourceLimits.MaxMemoryRequest=192UL<<20;
        ResourceLimits.Disk=0;
        ResourceLimits.Thread=2;
        ResourceLimits.ListLength=64;
    }

    static byte[] ConvertImage(byte[] source,string extension)
    {
        // Keep ordinary PNGs byte-identical. Verify pixels, not just the header.
        if(IsPng(source))return ValidatePng(source);
        if(source.AsSpan().StartsWith("PK\x03\x04"u8)){
            // Krita and OpenRaster store the flattened artwork under this fixed name.
            using var archive=new ZipArchive(new MemoryStream(source,false));
            var merged=archive.GetEntry("mergedimage.png")??throw new InvalidDataException();
            if(merged.Length>Design.ImageBytes)throw new InvalidDataException();
            using var entry=merged.Open();
            var png=ReadLimited(entry);
            if(!IsPng(png))throw new InvalidDataException();
            return ValidatePng(png);
        }
        bool gzip=source.AsSpan().StartsWith(new byte[]{0x1f,0x8b});
        if(gzip){
            using var compressed=new GZipStream(new MemoryStream(source,false),CompressionMode.Decompress);
            source=ReadLimited(compressed);
        }
        Configure();
        var format=MagickFormatInfo.Create(source)?.Format??MagickFormat.Unknown;
        // A Windows codec may recognize a container even when the extension is wrong.
        // Prefer the largest ICO frame, and use the OS HEVC decoder when available.
        if(!gzip&&format is MagickFormat.Ico or MagickFormat.Heic or MagickFormat.Heif or MagickFormat.Unknown){
            try{return WindowsCodec(source);}
            catch(Exception e) when(e is not SizeException and not OutOfMemoryException){}
        }
        if(format==MagickFormat.Unknown){
            if(IsSvg(source))format=MagickFormat.Svg;
            else if(source.AsSpan().EndsWith("TRUEVISION-XFILE.\0"u8))format=MagickFormat.Tga;
            else if(Allowed.Contains(extension)&&Enum.TryParse<MagickFormat>(extension,true,out var hint))format=hint;
        }
        bool vector=format is MagickFormat.Svg or MagickFormat.Rsvg;
        if(gzip&&!vector)throw new InvalidDataException();
        if(vector){
            if(!IsSvg(source))throw new InvalidDataException();
            format=MagickFormat.Rsvg;
        }
        if(!Allowed.Contains(format.ToString()))throw new InvalidDataException();
        var settings=new MagickReadSettings{Format=format,FrameIndex=0,FrameCount=1,BackgroundColor=MagickColors.Transparent};
        using var image=new MagickImage();
        image.Ping(source,settings);
        Check(image.Width,image.Height);
        if(vector){
            // Render at atlas resolution instead of enlarging the raster of a small icon.
            double scale=(double)ImageImport.MaxSide/Math.Max(image.Width,image.Height);
            settings.Width=(uint)Math.Max(1,Math.Round(image.Width*scale));
            settings.Height=(uint)Math.Max(1,Math.Round(image.Height*scale));
        }
        image.Read(source,settings);
        Check(image.Width,image.Height);
        if(format==MagickFormat.Jpeg&&image.Orientation is Orientation.Undefined or Orientation.TopLeft
            &&image.ColorSpace is ColorSpace.sRGB or ColorSpace.Gray)return source;
        image.AutoOrient();
        image.ColorSpace=ColorSpace.sRGB;
        image.Strip();
        if(Math.Max(image.Width,image.Height)>ImageImport.MaxSide)image.Resize(ImageImport.MaxSide,ImageImport.MaxSide);
        return image.ToByteArray(MagickFormat.Png32);
    }

    static bool IsPng(byte[] bytes)=>bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10});
    static byte[] ValidatePng(byte[] png)
    {
        if(png.Length<24)throw new InvalidDataException();
        Check(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)),
              System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)));
        Sprite.FromImage(png);
        return png;
    }

    static bool IsSvg(byte[] data)
    {
        try{
            using var xml=XmlReader.Create(new MemoryStream(data,false),new XmlReaderSettings{
                DtdProcessing=DtdProcessing.Ignore,XmlResolver=null,MaxCharactersInDocument=Design.ImageBytes
            });
            return xml.MoveToContent()==XmlNodeType.Element&&xml.LocalName=="svg";
        }catch(XmlException){return false;}
    }

    // Additional WIC codecs installed on this PC can supply formats without a bundled reader.
    static byte[] WindowsCodec(byte[] source)
    {
        using var stream=new MemoryStream(source,false);
        var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnDemand);
        BitmapSource frame=decoder is IconBitmapDecoder?
            decoder.Frames.MaxBy(f=>(long)f.PixelWidth*f.PixelHeight)!:decoder.Frames[0];
        Check(frame.PixelWidth,frame.PixelHeight);
        double scale=(double)ImageImport.MaxSide/Math.Max(frame.PixelWidth,frame.PixelHeight);
        if(scale<1)frame=new TransformedBitmap(frame,new ScaleTransform(scale,scale));
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0)));
        using var output=new MemoryStream();
        png.Save(output);
        return output.ToArray();
    }
}
