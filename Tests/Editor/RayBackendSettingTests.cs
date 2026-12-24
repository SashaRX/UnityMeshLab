using System.IO;
using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // Fast Ray Queries is shown only where the package has its library, for whatever system: the build for the Asset Store
    // (Tools~/store_package.py) has none.
    public sealed class RayBackendSettingTests
    {
        string root;

        [SetUp]
        public void MakeFolder()
        {
            root = Path.Combine(Path.GetTempPath(), "MeshLabRayBackend_" + Path.GetRandomFileName());
            Directory.CreateDirectory(Path.Combine(root, "Plugins/x86_64"));
        }

        [TearDown]
        public void DeleteFolder() => Directory.Delete(root, true);

        [Test]
        public void APackageWithoutTheLibraryHasNoSetting()
        {
            Assert.IsFalse(RayBackendSetting.InPackage(root));
        }

        [TestCase("meshlab-rays.dll")]
        [TestCase("libmeshlab-rays.so")]
        public void TheLibraryOfAnySystemIsEnough(string file)
        {
            File.WriteAllBytes(Path.Combine(root, "Plugins/x86_64", file), new byte[] { 0 });
            Assert.IsTrue(RayBackendSetting.InPackage(root));
        }

        [Test]
        public void APackageCopiedIntoAssetsKeepsTheSetting()
        {
            Assert.IsTrue(RayBackendSetting.InPackage(null));
        }
    }
}
