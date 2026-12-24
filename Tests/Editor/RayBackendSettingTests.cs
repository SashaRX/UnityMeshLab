using NUnit.Framework;

namespace SashaRX.UnityMeshLab.Tests
{
    // Fast Ray Queries is shown only where the project has its library, for whatever system: the build for the Asset Store
    // (Tools~/store_package.py) has none.
    public sealed class RayBackendSettingTests
    {
        [Test]
        public void WithoutTheLibraryThereIsNoSetting()
        {
            Assert.IsFalse(RayBackendSetting.Among(new string[0]));
            Assert.IsFalse(RayBackendSetting.Among(new[]
            {
                "Packages/com.sasharx.unitymeshlab/Plugins/x86_64/xatlas-unity.dll",
                "Packages/com.sasharx.unitymeshlab/Plugins/x86_64/libmeshlab_foil.so",
            }));
        }

        [TestCase("Packages/com.sasharx.unitymeshlab/Plugins/x86_64/meshlab-rays.dll")]
        [TestCase("Packages/com.sasharx.unitymeshlab/Plugins/x86_64/libmeshlab-rays.so")]
        [TestCase("Assets/Mesh Lab/Plugins/x86_64/meshlab-rays.dll")]
        public void TheLibraryOfAnySystemIsEnough(string path)
        {
            Assert.IsTrue(RayBackendSetting.Among(new[] { path }));
        }

        [Test]
        public void ThisPackageShowsItWhereItsLibraryAnswers()
        {
            if (!TriangleRays.NativeAvailable) Assert.Ignore("The meshlab-rays plugin is not in this package.");
            Assert.IsTrue(RayBackendSetting.Shown);
        }
    }
}
