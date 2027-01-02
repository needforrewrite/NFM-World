using System.Numerics;
using System.Runtime.InteropServices;
using NFMWorld.Shaders;

namespace NFMWorld.Graphics;

/// <summary>One uniform block of a program, for a backend that keeps the block's bytes on the CPU.</summary>
public sealed class UniformBlockLayout
{
    // By 16-byte register, which is where a matrix always starts.
    private readonly bool[] _matrices;

    /// <summary>Rounded up to the 16 bytes every backend wants, or zero when the program has no such block.</summary>
    public int Size { get; }

    public UniformBlockLayout(ShaderReflection reflection, int block)
    {
        var end = 0;

        foreach (var uniform in reflection.Uniforms)
        {
            if (uniform.Block == block)
                end = Math.Max(end, uniform.Offset + uniform.SizeInBytes);
        }

        Size = (end + 15) & ~15;
        _matrices = new bool[Size / 16];

        foreach (var uniform in reflection.Uniforms)
        {
            if (uniform.Block == block && uniform.Type == UniformType.Matrix4x4)
                _matrices[uniform.Offset / 16] = true;
        }
    }

    /// <summary>
    /// Writes a value into the block's bytes. Callers hold matrices row-major and every shader form declares them
    /// column-major, so those are transposed.
    /// </summary>
    public void Write(Span<byte> bytes, int offset, ReadOnlySpan<byte> value)
    {
        if (offset + value.Length > Size)
        {
            throw new ArgumentOutOfRangeException(
                nameof(offset),
                $"Uniform write of {value.Length} byte(s) at offset {offset} does not fit the {Size}-byte block the bound pipeline declares."
            );
        }

        if (offset % 16 == 0 && _matrices[offset / 16])
        {
            var transposed = Matrix4x4.Transpose(MemoryMarshal.Read<Matrix4x4>(value));
            MemoryMarshal.Write(bytes[offset..], in transposed);

            return;
        }

        value.CopyTo(bytes[offset..]);
    }
}
