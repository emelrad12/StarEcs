namespace StarEcs.Physics.Tests.World;

[TestClass]
public sealed class PhysicsSettingsTest
{
    [TestMethod]
    public void Constructor_Default_UsesSpecDefaults()
    {
        PhysicsSettings settings = new();

        Assert.AreEqual(1f, settings.LengthUnitsPerMeter);
        Assert.AreEqual(4, settings.SubstepCount);
        Assert.AreEqual(30f, settings.ContactHertz);
        Assert.AreEqual(10f, settings.ContactDampingRatio);
        Assert.AreEqual(3f, settings.MaxContactPushSpeed);
        Assert.AreEqual(0.005f, settings.LinearSlop);
        Assert.AreEqual(1f, settings.RestitutionThreshold);
        Assert.AreEqual(1f, settings.HitEventThreshold);
        Assert.AreEqual(400f, settings.MaxLinearSpeed);
        Assert.AreEqual(0.1f, settings.DefaultLinearDrag);
        Assert.AreEqual(0.1f, settings.DefaultAngularDrag);
        Assert.AreEqual(4f, settings.GridCellSize);
    }

    [TestClass]
    public sealed class Resolve
    {
        [TestMethod]
        public void Resolve_TenUnitsPerMeter_ScalesDistancesAndSpeeds()
        {
            ResolvedSettings resolved = new PhysicsSettings { LengthUnitsPerMeter = 10 }.Resolve();

            Assert.AreEqual(0.05f, resolved.LinearSlop, 1e-6f);
            Assert.AreEqual(30f, resolved.MaxContactPushSpeed, 1e-4f);
            Assert.AreEqual(10f, resolved.RestitutionThreshold, 1e-4f);
            Assert.AreEqual(10f, resolved.HitEventThreshold, 1e-4f);
            Assert.AreEqual(4000f, resolved.MaxLinearSpeed, 1e-2f);
            Assert.AreEqual(40f, resolved.GridCellSize, 1e-4f);
        }

        [TestMethod]
        public void Resolve_TenUnitsPerMeter_KeepsUnitlessValues()
        {
            ResolvedSettings resolved = new PhysicsSettings { LengthUnitsPerMeter = 10 }.Resolve();

            Assert.AreEqual(4, resolved.SubstepCount);
            Assert.AreEqual(30f, resolved.ContactHertz);
            Assert.AreEqual(10f, resolved.ContactDampingRatio);
            Assert.AreEqual(0.1f, resolved.DefaultLinearDrag);
            Assert.AreEqual(0.1f, resolved.DefaultAngularDrag);
        }

        [TestMethod]
        public void Resolve_SpeculativeDistance_IsFourLinearSlops()
        {
            ResolvedSettings resolved = new PhysicsSettings { LengthUnitsPerMeter = 10, LinearSlop = 0.01f }.Resolve();

            Assert.AreEqual(0.4f, resolved.SpeculativeDistance, 1e-6f);
        }

        [TestMethod]
        [DataRow(nameof(PhysicsSettings.LengthUnitsPerMeter), 0f)]
        [DataRow(nameof(PhysicsSettings.LengthUnitsPerMeter), float.NaN)]
        [DataRow(nameof(PhysicsSettings.LengthUnitsPerMeter), float.PositiveInfinity)]
        [DataRow(nameof(PhysicsSettings.SubstepCount), 0f)]
        [DataRow(nameof(PhysicsSettings.ContactHertz), 0f)]
        [DataRow(nameof(PhysicsSettings.ContactHertz), float.NaN)]
        [DataRow(nameof(PhysicsSettings.ContactDampingRatio), -1f)]
        [DataRow(nameof(PhysicsSettings.MaxContactPushSpeed), -1f)]
        [DataRow(nameof(PhysicsSettings.LinearSlop), 0f)]
        [DataRow(nameof(PhysicsSettings.RestitutionThreshold), -1f)]
        [DataRow(nameof(PhysicsSettings.HitEventThreshold), float.NaN)]
        [DataRow(nameof(PhysicsSettings.MaxLinearSpeed), 0f)]
        [DataRow(nameof(PhysicsSettings.DefaultLinearDrag), -0.5f)]
        [DataRow(nameof(PhysicsSettings.DefaultAngularDrag), float.PositiveInfinity)]
        [DataRow(nameof(PhysicsSettings.GridCellSize), 0f)]
        public void Resolve_InvalidSetting_ThrowsNamingTheSetting(string setting, float value)
        {
            var exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => With(setting, value).Resolve());

            Assert.AreEqual(setting, exception.ParamName);
        }

        [TestMethod]
        [DataRow(nameof(PhysicsSettings.ContactDampingRatio))]
        [DataRow(nameof(PhysicsSettings.MaxContactPushSpeed))]
        [DataRow(nameof(PhysicsSettings.RestitutionThreshold))]
        [DataRow(nameof(PhysicsSettings.HitEventThreshold))]
        [DataRow(nameof(PhysicsSettings.DefaultLinearDrag))]
        [DataRow(nameof(PhysicsSettings.DefaultAngularDrag))]
        public void Resolve_ZeroWhereAllowed_DoesNotThrow(string setting) => With(setting, 0).Resolve();

        private static PhysicsSettings With(string setting, float value) => setting switch
        {
            nameof(PhysicsSettings.LengthUnitsPerMeter) => new() { LengthUnitsPerMeter = value },
            nameof(PhysicsSettings.SubstepCount) => new() { SubstepCount = (int)value },
            nameof(PhysicsSettings.ContactHertz) => new() { ContactHertz = value },
            nameof(PhysicsSettings.ContactDampingRatio) => new() { ContactDampingRatio = value },
            nameof(PhysicsSettings.MaxContactPushSpeed) => new() { MaxContactPushSpeed = value },
            nameof(PhysicsSettings.LinearSlop) => new() { LinearSlop = value },
            nameof(PhysicsSettings.RestitutionThreshold) => new() { RestitutionThreshold = value },
            nameof(PhysicsSettings.HitEventThreshold) => new() { HitEventThreshold = value },
            nameof(PhysicsSettings.MaxLinearSpeed) => new() { MaxLinearSpeed = value },
            nameof(PhysicsSettings.DefaultLinearDrag) => new() { DefaultLinearDrag = value },
            nameof(PhysicsSettings.DefaultAngularDrag) => new() { DefaultAngularDrag = value },
            nameof(PhysicsSettings.GridCellSize) => new() { GridCellSize = value },
            _ => throw new ArgumentOutOfRangeException(nameof(setting), setting, null),
        };
    }
}
