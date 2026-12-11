using System.Buffers.Binary;

using CloudTask.Application.Abstractions;
using CloudTask.Infrastructure;

using Microsoft.Extensions.DependencyInjection;

namespace CloudTask.UnitTests.Infrastructure;

public sealed class PasswordHasherTests
{
    private const string Password = "correct horse battery";

    // Resolved through the real registration; the connection string is never used here.
    private static readonly IPasswordHasher Hasher = new ServiceCollection()
        .AddInfrastructure("Host=unused")
        .BuildServiceProvider()
        .GetRequiredService<IPasswordHasher>();

    [Fact]
    public void Hash_IsNotThePasswordAndVerifies()
    {
        var hash = Hasher.Hash(Password);

        Assert.DoesNotContain(Password, hash, StringComparison.Ordinal);
        Assert.Equal(PasswordCheck.Success, Hasher.Verify(hash, Password));
        Assert.Equal(PasswordCheck.Failed, Hasher.Verify(hash, Password + "!"));
    }

    [Fact]
    public void SamePassword_GetsDifferentHashes_BecauseOfTheRandomSalt() =>
        Assert.NotEqual(Hasher.Hash(Password), Hasher.Hash(Password));

    [Fact]
    public void Hash_UsesPbkdf2Sha512With210000Iterations()
    {
        // Identity v3 format: [0x01][PRF: 4 bytes][iterations: 4 bytes][salt length: 4 bytes][salt][subkey], big-endian.
        var bytes = Convert.FromBase64String(Hasher.Hash(Password));

        Assert.Equal(0x01, bytes[0]);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(1))); // 2 = HMACSHA512
        Assert.Equal(210_000u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(5)));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(9))); // 128-bit salt
    }

    [Fact]
    public void Verify_GarbageHash_FailsInsteadOfThrowing() =>
        Assert.Equal(PasswordCheck.Failed, Hasher.Verify("bm90LWEtaGFzaA==", Password));
}