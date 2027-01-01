using System;
using System.IO;
using Godot;
using PrecisionArena.ClientCore;

namespace PrecisionArena.Client;

/// <summary>The player's own cursor image, kept at <c>&lt;data&gt;/cursors/custom.png</c>. Files are untrusted: size and PNG header are checked before Godot's decoder sees the bytes.</summary>
public sealed class CustomCursorImage
{
    private const string DecodeFailure = "The image could not be read.";
    private readonly string _directory;

    public CustomCursorImage(string dataDirectory)
    {
        _directory = Path.Combine(dataDirectory, "cursors");
        StoredPath = Path.Combine(_directory, "custom.png");
    }

    public string StoredPath { get; }

    public Texture2D? Texture { get; private set; }

    public Image? Image { get; private set; }

    /// <summary>Loads the stored file. Null on success or when there is none, otherwise a message; a failure leaves no image.</summary>
    public string? Load()
    {
        Image = null;
        Texture = null;
        try
        {
            string? message = ReadAndDecode(StoredPath, out _, out Image? image);
            if (message is null)
            {
                Set(image!);
            }

            return message;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return DecodeFailure;
        }
    }

    /// <summary>Copies a PNG into the data directory. Null on success, otherwise a message; a refused file leaves the stored one untouched.</summary>
    public string? Import(string sourcePath)
    {
        string temp = StoredPath + ".tmp";
        try
        {
            if (ReadAndDecode(sourcePath, out byte[] bytes, out Image? image) is { } message)
            {
                return message;
            }

            Directory.CreateDirectory(_directory);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, StoredPath, overwrite: true);
            Set(image!);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return DecodeFailure;
        }
        finally
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                // A leftover temp file is harmless; the next import overwrites it.
            }
        }
    }

    private static string? ReadAndDecode(string path, out byte[] bytes, out Image? image)
    {
        image = null;
        using var source = File.OpenRead(path);
        if (CustomCursorImageRules.ReadForDecode(source, out bytes) is { } message)
        {
            return message;
        }

        var decoded = new Image();
        if (decoded.LoadPngFromBuffer(bytes) != Error.Ok || decoded.IsEmpty())
        {
            return DecodeFailure;
        }

        decoded.Convert(Image.Format.Rgba8);
        image = decoded;
        return null;
    }

    private void Set(Image image)
    {
        Image = image;
        Texture = ImageTexture.CreateFromImage(image);
    }
}
