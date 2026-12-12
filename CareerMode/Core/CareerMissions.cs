using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using SFS;
using SFS.Career;
using SFS.Parts;
using SFS.Parts.Modules;
using SFS.UI;
using SFS.World;
using SFS.WorldBase;
using UnityEngine;

namespace CareerMode.Core
{
    public enum MissionCategory
    {
        SpeedFlight,
        PartTests,
        Orbital,
        Rovers,
        Landmarks,
        DeepSpace
    }

    public enum MissionAtmoRequirement
    {
        None,
        Lower,
        Upper,
        AnyAtmo
    }

    public enum MissionKind
    {
        SpeedReturn,
        PartTest,
        AltitudeOrOrbit,
        RoverDrive,
        LandmarkLanding,
        SampleOrSurveyReturn
    }

    public class MissionDef
    {
        public string Id;
        public string ChainId;
        public int Tier;
        public string PrerequisiteId;
        public MissionCategory Category;
        public MissionKind Kind;
        public string Title;
        public string Description;
        public string ObjectiveSummary;
        public double RewardK;
        public string TargetBody;
        public string[] AllowedBodies;
        public bool RequiresReturnToEarth;
        public bool IsPartTest;
        public string[] RequiredPartNames;
        public string[] LoanPartNames;
        public string[] PreviewBuilderPartIds;
        public double MinSpeed;
        public MissionAtmoRequirement AtmoReq;
        public double MinAglMeters;
        public double MinApoapsisBonusMeters;
        public bool RequireOrbit;
        public bool RequireLanded;
        public double TargetDriveMeters;
        public string[] LandmarkHints;
        public string LandmarkDisplayName;
        public double FallbackLandmarkAngleDeg;
        public float RowIndex;
        public int ColumnIndex;
    }

    /// <summary>
    /// KSP-style tiered contracts & progression missions:
    /// - Tiered Speed Flight & Return contracts (Lower & Upper Atmosphere, then Mars/Venus)
    /// - Non-OP Part Testing contracts (Strut, Parachute, Separator, Heat Shield, Landing Leg, RCS) with temporary part loans
    /// - Altitude & Orbital Infrastructure contracts
    /// - Planetary Rover Expeditions (Earth Proving Grounds -> Moon -> Mars -> Mercury -> Titan) with temporary Rover Wheel loans
    /// - Planetary Landmark Landings (Moon, Mars, Mercury) with live surface bearing/distance guidance
    /// - Deep-Space Sample Return contracts for late-game funds
    ///
    /// State persists atomically inside CareerState.main.state.unlocked_Upgrades (__mis:act:*, __mis:done:*, __mis:prog:*)
    /// and per-pod return tokens live in PodLedger ("mis:<id>") so quicksaves, reverts, and docking stay exploit-free.
    /// </summary>
    public static class CareerMissions
    {
        public const int MaxActiveMissions = 4;

        private const string ActivePrefix = "__mis:act:";
        private const string DonePrefix = "__mis:done:";
        private const string ProgPrefix = "__mis:prog:";
        private const BindingFlags AnyFlags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static readonly List<MissionDef> allMissions = new List<MissionDef>();
        private static readonly Dictionary<string, MissionDef> byId = new Dictionary<string, MissionDef>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Double2> lastRoverPosByRocketAndMission = new Dictionary<string, Double2>(StringComparer.Ordinal);
        private static readonly Dictionary<string, double> pendingProgressSaveBuffer = new Dictionary<string, double>(StringComparer.Ordinal);
        private static readonly HashSet<string> loggedLandmarksForPlanet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> notifiedReadyTestKeys = new HashSet<string>(StringComparer.Ordinal);

        static CareerMissions()
        {
            BuildCatalog();
        }

        public static IReadOnlyList<MissionDef> AllMissions => allMissions;

        public static void ClearRuntimeState()
        {
            lastRoverPosByRocketAndMission.Clear();
            pendingProgressSaveBuffer.Clear();
            notifiedReadyTestKeys.Clear();
        }

        public static string GetCategoryLabel(MissionCategory cat)
        {
            switch (cat)
            {
                case MissionCategory.SpeedFlight: return "Speed Flight";
                case MissionCategory.PartTests: return "Part Tests";
                case MissionCategory.Orbital: return "Orbital";
                case MissionCategory.Rovers: return "Rovers";
                case MissionCategory.Landmarks: return "Landmarks";
                case MissionCategory.DeepSpace: return "Deep Space";
                default: return cat.ToString();
            }
        }

        private static void Register(MissionDef def)
        {
            if (def == null || string.IsNullOrEmpty(def.Id)) return;
            allMissions.Add(def);
            byId[def.Id] = def;
        }

        private static void BuildCatalog()
        {
            allMissions.Clear();
            byId.Clear();

            // Row 0: Speed Flight & Atmospheric Trials
            Register(new MissionDef
            {
                Id = "mis_speed_1",
                ChainId = "speed",
                Tier = 1,
                RowIndex = 0,
                ColumnIndex = 0,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Speed Flight I",
                Description = "Fly a controlled craft through Earth's lower atmosphere (>= 5 km AGL) at 260 m/s or faster, then land and recover safely on Earth.",
                ObjectiveSummary = "Earth Lower Atmo >= 260 m/s + Return",
                RewardK = 28.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.Lower,
                MinSpeed = 260.0
            });
            Register(new MissionDef
            {
                Id = "mis_speed_2",
                ChainId = "speed",
                Tier = 2,
                PrerequisiteId = "mis_speed_1",
                RowIndex = 0,
                ColumnIndex = 1,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Speed Flight II",
                Description = "Push into supersonic flight inside Earth's lower atmosphere (>= 600 m/s) and bring the capsule or probe back safely.",
                ObjectiveSummary = "Earth Lower Atmo >= 600 m/s + Return",
                RewardK = 55.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.Lower,
                MinSpeed = 600.0
            });
            Register(new MissionDef
            {
                Id = "mis_speed_3",
                ChainId = "speed",
                Tier = 3,
                PrerequisiteId = "mis_speed_2",
                RowIndex = 0,
                ColumnIndex = 2,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Speed Flight III",
                Description = "Reach hypersonic speed (>= 1,400 m/s) inside Earth's upper atmosphere and return safely for recovery.",
                ObjectiveSummary = "Earth Upper Atmo >= 1,400 m/s + Return",
                RewardK = 95.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.Upper,
                MinSpeed = 1400.0
            });
            Register(new MissionDef
            {
                Id = "mis_speed_4",
                ChainId = "speed",
                Tier = 4,
                PrerequisiteId = "mis_speed_3",
                RowIndex = 0,
                ColumnIndex = 3,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Martian Mach Pass",
                Description = "Enter Mars's atmosphere at >= 900 m/s with an active pod and return telemetry safely to Earth.",
                ObjectiveSummary = "Mars Atmo >= 900 m/s + Return",
                RewardK = 380.0,
                TargetBody = "Mars",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.AnyAtmo,
                MinSpeed = 900.0
            });
            Register(new MissionDef
            {
                Id = "mis_speed_5",
                ChainId = "speed",
                Tier = 5,
                PrerequisiteId = "mis_speed_4",
                RowIndex = 0,
                ColumnIndex = 4,
                Category = MissionCategory.SpeedFlight,
                Kind = MissionKind.SpeedReturn,
                Title = "Cytherean Aeropass",
                Description = "Skim through Venus's upper atmosphere at >= 1,600 m/s and return the data capsule safely to Earth.",
                ObjectiveSummary = "Venus Upper Atmo >= 1,600 m/s + Return",
                RewardK = 540.0,
                TargetBody = "Venus",
                RequiresReturnToEarth = true,
                AtmoReq = MissionAtmoRequirement.Upper,
                MinSpeed = 1600.0
            });

            // Row 1: Part Testing Contracts (non-OP parts only, temporary loan granted while active)
            Register(new MissionDef
            {
                Id = "mis_test_1",
                ChainId = "parts",
                Tier = 1,
                RowIndex = 1,
                ColumnIndex = 0,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Pad Test: Structural Strut",
                Description = "Attach a Structural Part (Strut, loaned temporarily for this contract) onto a rocket at the Earth launchpad and click Run Test in the Career HUD.",
                ObjectiveSummary = "Earth Landed + Strut mounted",
                RewardK = 18.0,
                TargetBody = "Earth",
                IsPartTest = true,
                RequireLanded = true,
                RequiredPartNames = new[] { "Strut", "Strut 2" },
                LoanPartNames = new[] { "Strut", "Strut 2" },
                PreviewBuilderPartIds = new[] { "Strut", "Strut 2" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_2",
                ChainId = "parts",
                Tier = 2,
                PrerequisiteId = "mis_test_1",
                RowIndex = 1,
                ColumnIndex = 1,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Flight Test: Side Parachute",
                Description = "Carry a Side Parachute (loaned temporarily) through Earth's lower atmosphere at >= 110 m/s and trigger the part test in the Career HUD.",
                ObjectiveSummary = "Earth Lower Atmo >= 110 m/s + Side Parachute",
                RewardK = 34.0,
                TargetBody = "Earth",
                IsPartTest = true,
                AtmoReq = MissionAtmoRequirement.Lower,
                MinSpeed = 110.0,
                RequiredPartNames = new[] { "Parachute Side" },
                LoanPartNames = new[] { "Parachute Side" },
                PreviewBuilderPartIds = new[] { "Parachute Side" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_3",
                ChainId = "parts",
                Tier = 3,
                PrerequisiteId = "mis_test_2",
                RowIndex = 1,
                ColumnIndex = 2,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Upper-Atmo Test: Side Separator",
                Description = "Bring a Side Separator (loaned temporarily) into Earth's upper atmosphere and execute the separation telemetry test in the Career HUD.",
                ObjectiveSummary = "Earth Upper Atmo + Side Separator",
                RewardK = 58.0,
                TargetBody = "Earth",
                IsPartTest = true,
                AtmoReq = MissionAtmoRequirement.Upper,
                RequiredPartNames = new[] { "Side Separator" },
                LoanPartNames = new[] { "Side Separator" },
                PreviewBuilderPartIds = new[] { "Side Separator" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_4",
                ChainId = "parts",
                Tier = 4,
                PrerequisiteId = "mis_test_3",
                RowIndex = 1,
                ColumnIndex = 3,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Thermal Test: Heat Shield",
                Description = "Test a Heat Shield (loaned temporarily) at >= 950 m/s inside Earth's atmosphere and run the thermal test in the Career HUD.",
                ObjectiveSummary = "Earth Atmo >= 950 m/s + Heat Shield",
                RewardK = 90.0,
                TargetBody = "Earth",
                IsPartTest = true,
                AtmoReq = MissionAtmoRequirement.AnyAtmo,
                MinSpeed = 950.0,
                RequiredPartNames = new[] { "Heat Shield", "Heat Shield Hollow" },
                LoanPartNames = new[] { "Heat Shield", "Heat Shield Hollow" },
                PreviewBuilderPartIds = new[] { "Heat Shield@2", "Heat Shield@3" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_5",
                ChainId = "parts",
                Tier = 5,
                PrerequisiteId = "mis_test_4",
                RowIndex = 1,
                ColumnIndex = 4,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Vacuum Test: Landing Leg",
                Description = "Carry a Landing Leg (loaned temporarily) out of Earth's atmosphere into space and click Run Test in the Career HUD.",
                ObjectiveSummary = "Space above Earth + Landing Leg",
                RewardK = 135.0,
                TargetBody = "Earth",
                IsPartTest = true,
                MinAglMeters = 35000.0,
                RequiredPartNames = new[] { "Landing Leg", "Landing Leg Big" },
                LoanPartNames = new[] { "Landing Leg", "Landing Leg Big" },
                PreviewBuilderPartIds = new[] { "Landing Leg", "Landing Leg Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_test_6",
                ChainId = "parts",
                Tier = 6,
                PrerequisiteId = "mis_test_5",
                RowIndex = 1,
                ColumnIndex = 5,
                Category = MissionCategory.PartTests,
                Kind = MissionKind.PartTest,
                Title = "Orbital Test: RCS Thruster",
                Description = "Achieve a stable Earth orbit with an RCS Thruster or Block (loaned temporarily) and trigger orbital attitude calibration.",
                ObjectiveSummary = "Earth Orbit + RCS Thruster",
                RewardK = 195.0,
                TargetBody = "Earth",
                IsPartTest = true,
                RequireOrbit = true,
                RequiredPartNames = new[] { "RCS", "RCS V2", "RCS Block", "RCS Block V2" },
                LoanPartNames = new[] { "RCS", "RCS V2", "RCS Block", "RCS Block V2" },
                PreviewBuilderPartIds = new[] { "RCS", "RCS Block" }
            });

            // Row 2: Altitude & Orbital Contracts
            Register(new MissionDef
            {
                Id = "mis_alt_1",
                ChainId = "orbital",
                Tier = 1,
                RowIndex = 2,
                ColumnIndex = 0,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "Sounding Rocket 15 km",
                Description = "Launch a controlled sounding rocket above 15 km AGL over Earth and return safely for recovery.",
                ObjectiveSummary = "Earth >= 15 km AGL + Return",
                RewardK = 24.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                MinAglMeters = 15000.0
            });
            Register(new MissionDef
            {
                Id = "mis_alt_2",
                ChainId = "orbital",
                Tier = 2,
                PrerequisiteId = "mis_alt_1",
                RowIndex = 2,
                ColumnIndex = 1,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "Karman Boundary Hop",
                Description = "Exit Earth's atmosphere completely into space and recover your capsule or probe safely on Earth.",
                ObjectiveSummary = "Exit Earth Atmosphere + Return",
                RewardK = 48.0,
                TargetBody = "Earth",
                RequiresReturnToEarth = true,
                MinAglMeters = 62000.0
            });
            Register(new MissionDef
            {
                Id = "mis_orb_1",
                ChainId = "orbital",
                Tier = 3,
                PrerequisiteId = "mis_alt_2",
                RowIndex = 2,
                ColumnIndex = 2,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "High-Altitude Earth Relay",
                Description = "Place a controlled craft into a stable Earth orbit with apoapsis at least 300 km above Earth's surface.",
                ObjectiveSummary = "Earth Orbit (Apoapsis >= 300 km)",
                RewardK = 115.0,
                TargetBody = "Earth",
                RequireOrbit = true,
                MinApoapsisBonusMeters = 300000.0
            });
            Register(new MissionDef
            {
                Id = "mis_orb_2",
                ChainId = "orbital",
                Tier = 4,
                PrerequisiteId = "mis_orb_1",
                RowIndex = 2,
                ColumnIndex = 3,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "Lunar Solar Survey Orbit",
                Description = "Place a controlled craft equipped with a Solar Panel (loaned if locked) into stable lunar orbit.",
                ObjectiveSummary = "Moon Orbit + Solar Panel",
                RewardK = 210.0,
                TargetBody = "Moon",
                RequireOrbit = true,
                RequiredPartNames = new[] { "Solar Array 2", "Solar Array 3" },
                LoanPartNames = new[] { "Solar Array 2", "Solar Array 3" },
                PreviewBuilderPartIds = new[] { "Solar Array 2", "Solar Array 3" }
            });
            Register(new MissionDef
            {
                Id = "mis_orb_3",
                ChainId = "orbital",
                Tier = 5,
                PrerequisiteId = "mis_orb_2",
                RowIndex = 2,
                ColumnIndex = 4,
                Category = MissionCategory.Orbital,
                Kind = MissionKind.AltitudeOrOrbit,
                Title = "Jovian System Explorer",
                Description = "Achieve a stable orbit around Jupiter or any Galilean moon (Io, Europa, Ganymede, or Callisto).",
                ObjectiveSummary = "Orbit Jupiter or Galilean Moon",
                RewardK = 680.0,
                TargetBody = "Jupiter",
                AllowedBodies = new[] { "Jupiter", "Io", "Europa", "Ganymede", "Callisto" },
                RequireOrbit = true
            });

            // Row 3: Planetary Rover Expeditions (wheels temporarily loaned!)
            Register(new MissionDef
            {
                Id = "mis_rov_1",
                ChainId = "rovers",
                Tier = 1,
                RowIndex = 3,
                ColumnIndex = 0,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Proving Grounds Rover",
                Description = "Build a rover using Rover Wheels (loaned temporarily!) and drive 200 meters across Earth's surface.",
                ObjectiveSummary = "Earth Surface: Drive 200 m (>= 2 Wheels)",
                RewardK = 42.0,
                TargetBody = "Earth",
                TargetDriveMeters = 200.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_rov_2",
                ChainId = "rovers",
                Tier = 2,
                PrerequisiteId = "mis_rov_1",
                RowIndex = 3,
                ColumnIndex = 1,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Lunar Regolith Rover",
                Description = "Land a wheeled rover on the Moon (Rover Wheels loaned temporarily!) and drive 300 meters across the surface.",
                ObjectiveSummary = "Moon Surface: Drive 300 m (>= 2 Wheels)",
                RewardK = 240.0,
                TargetBody = "Moon",
                TargetDriveMeters = 300.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_rov_3",
                ChainId = "rovers",
                Tier = 3,
                PrerequisiteId = "mis_rov_2",
                RowIndex = 3,
                ColumnIndex = 2,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Martian Pathfinder Rover",
                Description = "Deploy a rover on Mars (Rover Wheels loaned temporarily!) and drive 500 meters across Martian terrain.",
                ObjectiveSummary = "Mars Surface: Drive 500 m (>= 2 Wheels)",
                RewardK = 480.0,
                TargetBody = "Mars",
                TargetDriveMeters = 500.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_rov_4",
                ChainId = "rovers",
                Tier = 4,
                PrerequisiteId = "mis_rov_3",
                RowIndex = 3,
                ColumnIndex = 3,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Mercurian Solar Rover",
                Description = "Touch down on Mercury with a wheeled rover (Wheels loaned!) and traverse 450 meters across the cratered crust.",
                ObjectiveSummary = "Mercury Surface: Drive 450 m (>= 2 Wheels)",
                RewardK = 760.0,
                TargetBody = "Mercury",
                TargetDriveMeters = 450.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });
            Register(new MissionDef
            {
                Id = "mis_rov_5",
                ChainId = "rovers",
                Tier = 5,
                PrerequisiteId = "mis_rov_4",
                RowIndex = 3,
                ColumnIndex = 4,
                Category = MissionCategory.Rovers,
                Kind = MissionKind.RoverDrive,
                Title = "Titan Cryo-Rover",
                Description = "Land a rover on Titan (Wheels loaned!) and drive 600 meters through the frozen hydrocarbon plains.",
                ObjectiveSummary = "Titan Surface: Drive 600 m (>= 2 Wheels)",
                RewardK = 1250.0,
                TargetBody = "Titan",
                TargetDriveMeters = 600.0,
                LoanPartNames = new[] { "Wheel Medium", "Wheel Big" },
                PreviewBuilderPartIds = new[] { "Wheel Medium", "Wheel Big" }
            });

            // Row 4: Planetary Landmark Landings (mid/late progression)
            Register(new MissionDef
            {
                Id = "mis_lm_1",
                ChainId = "landmarks",
                Tier = 1,
                RowIndex = 4,
                ColumnIndex = 0,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Tycho Crater",
                Description = "Land a controlled craft inside the Moon's Tycho Crater landmark zone. Live bearing and angle guidance displays in Career HUD.",
                ObjectiveSummary = "Land at Moon -> Tycho Crater",
                RewardK = 260.0,
                TargetBody = "Moon",
                LandmarkDisplayName = "Tycho Crater",
                LandmarkHints = new[] { "Tycho" },
                FallbackLandmarkAngleDeg = 225.0
            });
            Register(new MissionDef
            {
                Id = "mis_lm_2",
                ChainId = "landmarks",
                Tier = 2,
                PrerequisiteId = "mis_lm_1",
                RowIndex = 4,
                ColumnIndex = 1,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Sea of Tranquility",
                Description = "Land at the Moon's Sea of Tranquility landmark and return the command pod safely to Earth.",
                ObjectiveSummary = "Moon Sea of Tranquility + Return",
                RewardK = 360.0,
                TargetBody = "Moon",
                RequiresReturnToEarth = true,
                LandmarkDisplayName = "Sea of Tranquility",
                LandmarkHints = new[] { "Tranquility", "Mare Tranquillitatis" },
                FallbackLandmarkAngleDeg = 60.0
            });
            Register(new MissionDef
            {
                Id = "mis_lm_3",
                ChainId = "landmarks",
                Tier = 3,
                PrerequisiteId = "mis_lm_2",
                RowIndex = 4,
                ColumnIndex = 2,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Olympus Mons",
                Description = "Navigate Martian entry and land a controlled craft on Mars's Olympus Mons landmark.",
                ObjectiveSummary = "Land at Mars -> Olympus Mons",
                RewardK = 560.0,
                TargetBody = "Mars",
                LandmarkDisplayName = "Olympus Mons",
                LandmarkHints = new[] { "Olympus" },
                FallbackLandmarkAngleDeg = 135.0
            });
            Register(new MissionDef
            {
                Id = "mis_lm_4",
                ChainId = "landmarks",
                Tier = 4,
                PrerequisiteId = "mis_lm_3",
                RowIndex = 4,
                ColumnIndex = 3,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Valles Marineris",
                Description = "Touch down inside Mars's Valles Marineris canyon landmark and return samples safely to Earth.",
                ObjectiveSummary = "Mars Valles Marineris + Return",
                RewardK = 820.0,
                TargetBody = "Mars",
                RequiresReturnToEarth = true,
                LandmarkDisplayName = "Valles Marineris",
                LandmarkHints = new[] { "Valles", "Marineris" },
                FallbackLandmarkAngleDeg = 310.0
            });
            Register(new MissionDef
            {
                Id = "mis_lm_5",
                ChainId = "landmarks",
                Tier = 5,
                PrerequisiteId = "mis_lm_4",
                RowIndex = 4,
                ColumnIndex = 4,
                Category = MissionCategory.Landmarks,
                Kind = MissionKind.LandmarkLanding,
                Title = "Landmark: Caloris Basin",
                Description = "Complete a precision landing inside Mercury's Caloris Basin landmark zone.",
                ObjectiveSummary = "Land at Mercury -> Caloris Basin",
                RewardK = 980.0,
                TargetBody = "Mercury",
                LandmarkDisplayName = "Caloris Basin",
                LandmarkHints = new[] { "Caloris" },
                FallbackLandmarkAngleDeg = 45.0
            });

            // Row 5: Deep-Space Sample Returns & Heavy Logistics (late game)
            Register(new MissionDef
            {
                Id = "mis_ds_1",
                ChainId = "deepspace",
                Tier = 1,
                RowIndex = 5,
                ColumnIndex = 0,
                Category = MissionCategory.DeepSpace,
                Kind = MissionKind.SampleOrSurveyReturn,
                Title = "Phobos / Deimos Sample Return",
                Description = "Land on Phobos or Deimos with a controlled pod and return regolith samples safely to Earth.",
                ObjectiveSummary = "Land on Phobos or Deimos + Return",
                RewardK = 590.0,
                TargetBody = "Phobos",
                AllowedBodies = new[] { "Phobos", "Deimos" },
                RequireLanded = true,
                RequiresReturnToEarth = true
            });
            Register(new MissionDef
            {
                Id = "mis_ds_2",
                ChainId = "deepspace",
                Tier = 2,
                PrerequisiteId = "mis_ds_1",
                RowIndex = 5,
                ColumnIndex = 1,
                Category = MissionCategory.DeepSpace,
                Kind = MissionKind.SampleOrSurveyReturn,
                Title = "Ceres Asteroid Prospecting",
                Description = "Land on dwarf planet Ceres and return mineral core samples safely to Earth.",
                ObjectiveSummary = "Land on Ceres + Return",
                RewardK = 740.0,
                TargetBody = "Ceres",
                RequireLanded = true,
                RequiresReturnToEarth = true
            });
            Register(new MissionDef
            {
                Id = "mis_ds_3",
                ChainId = "deepspace",
                Tier = 3,
                PrerequisiteId = "mis_ds_2",
                RowIndex = 5,
                ColumnIndex = 2,
                Category = MissionCategory.DeepSpace,
                Kind = MissionKind.SampleOrSurveyReturn,
                Title = "Europa Subsurface Ice Core",
                Description = "Land on Europa's icy crust and return cryogenic core samples safely back to Earth.",
                ObjectiveSummary = "Land on Europa + Return",
                RewardK = 1150.0,
                TargetBody = "Europa",
                RequireLanded = true,
                RequiresReturnToEarth = true
            });
            Register(new MissionDef
            {
                Id = "mis_ds_4",
                ChainId = "deepspace",
                Tier = 4,
                PrerequisiteId = "mis_ds_3",
                RowIndex = 5,
                ColumnIndex = 3,
                Category = MissionCategory.DeepSpace,
                Kind = MissionKind.SampleOrSurveyReturn,
                Title = "Outer Giants Telemetry Return",
                Description = "Enter orbit around Saturn, Uranus, or Neptune and bring the telemetry pod safely back to Earth.",
                ObjectiveSummary = "Orbit Saturn/Uranus/Neptune + Return",
                RewardK = 1550.0,
                TargetBody = "Saturn",
                AllowedBodies = new[] { "Saturn", "Uranus", "Neptune" },
                RequireOrbit = true,
                RequiresReturnToEarth = true
            });
        }

        public static MissionDef GetById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            MissionDef def;
            return byId.TryGetValue(id, out def) ? def : null;
        }

        private static List<string> GetUpgradesList(bool createIfMissing)
        {
            if (CareerState.main == null || CareerState.main.state == null) return null;
            if (CareerState.main.state.unlocked_Upgrades == null)
            {
                if (!createIfMissing) return null;
                CareerState.main.state.unlocked_Upgrades = new List<string>();
            }
            return CareerState.main.state.unlocked_Upgrades;
        }

        public static bool IsCompleted(string missionId)
        {
            var list = GetUpgradesList(false);
            return list != null && !string.IsNullOrEmpty(missionId) && list.Contains(DonePrefix + missionId);
        }

        public static bool IsActive(string missionId)
        {
            var list = GetUpgradesList(false);
            return list != null && !string.IsNullOrEmpty(missionId) && list.Contains(ActivePrefix + missionId);
        }

        public static bool ArePrerequisitesMet(MissionDef def)
        {
            if (def == null) return false;
            return string.IsNullOrEmpty(def.PrerequisiteId) || IsCompleted(def.PrerequisiteId);
        }

        public static List<MissionDef> GetActiveMissions()
        {
            var result = new List<MissionDef>();
            var list = GetUpgradesList(false);
            if (list == null) return result;
            foreach (MissionDef m in allMissions)
            {
                if (list.Contains(ActivePrefix + m.Id) && !list.Contains(DonePrefix + m.Id))
                    result.Add(m);
            }
            return result;
        }

        public static int GetActiveCount() => GetActiveMissions().Count;

        public static int GetCompletedCount()
        {
            var list = GetUpgradesList(false);
            if (list == null) return 0;
            int cnt = 0;
            foreach (MissionDef m in allMissions)
                if (list.Contains(DonePrefix + m.Id)) cnt++;
            return cnt;
        }

        public static double GetProgressMeters(string missionId)
        {
            var list = GetUpgradesList(false);
            if (list == null || string.IsNullOrEmpty(missionId)) return 0.0;
            string prefix = ProgPrefix + missionId + ":";
            foreach (string entry in list)
            {
                if (entry != null && entry.StartsWith(prefix, StringComparison.Ordinal))
                {
                    double val;
                    if (double.TryParse(entry.Substring(prefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture, out val))
                        return Math.Max(0.0, val);
                }
            }
            return 0.0;
        }

        private static void SetProgressMeters(string missionId, double meters)
        {
            var list = GetUpgradesList(true);
            if (list == null || string.IsNullOrEmpty(missionId)) return;
            string prefix = ProgPrefix + missionId + ":";
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] != null && list[i].StartsWith(prefix, StringComparison.Ordinal))
                    list.RemoveAt(i);
            }
            if (meters > 0.0)
                list.Add(prefix + Math.Round(meters, 1).ToString("0.#", CultureInfo.InvariantCulture));
        }

        public static bool AcceptMission(string missionId, out string message)
        {
            MissionDef def = GetById(missionId);
            if (def == null)
            {
                message = "Unknown mission.";
                return false;
            }
            if (IsCompleted(missionId))
            {
                message = "Mission already completed.";
                return false;
            }
            if (IsActive(missionId))
            {
                message = "Mission is already active.";
                return false;
            }
            if (!ArePrerequisitesMet(def))
            {
                MissionDef prereq = GetById(def.PrerequisiteId);
                message = "Complete Tier " + (prereq != null ? prereq.Tier : def.Tier - 1) +
                          " (" + (prereq != null ? prereq.Title : def.PrerequisiteId) + ") first.";
                return false;
            }
            if (GetActiveCount() >= MaxActiveMissions)
            {
                message = string.Format("Active mission limit reached ({0}/{1}). Complete or cancel one first.", MaxActiveMissions, MaxActiveMissions);
                return false;
            }

            var list = GetUpgradesList(true);
            if (list == null)
            {
                message = "Career state not ready.";
                return false;
            }

            list.Add(ActivePrefix + missionId);
            notifiedReadyTestKeys.RemoveWhere(k => k.EndsWith("|" + missionId, StringComparison.Ordinal));
            SaveHubPersistentSafe();

            message = "Accepted: " + def.Title + " (+" + CareerEconomy.FormatFunds(def.RewardK) + ")";
            if (def.LoanPartNames != null && def.LoanPartNames.Length > 0)
                message += " — Loaned test parts unlocked in Build!";
            CareerLog.Info(message);
            return true;
        }

        public static bool CancelMission(string missionId, out string message)
        {
            MissionDef def = GetById(missionId);
            if (!IsActive(missionId))
            {
                message = "Mission is not active.";
                return false;
            }

            var list = GetUpgradesList(false);
            if (list != null)
            {
                list.RemoveAll(s => s == ActivePrefix + missionId || (s != null && s.StartsWith(ProgPrefix + missionId + ":", StringComparison.Ordinal)));
            }
            pendingProgressSaveBuffer.Remove(missionId);
            notifiedReadyTestKeys.RemoveWhere(k => k.EndsWith("|" + missionId, StringComparison.Ordinal));
            SaveHubPersistentSafe();

            message = "Cancelled mission: " + (def != null ? def.Title : missionId);
            CareerLog.Info(message);
            return true;
        }

        private static void SaveHubPersistentSafe()
        {
            if (HubManager.main == null) return;
            try
            {
                MethodInfo m = HarmonyLib.AccessTools.Method(typeof(HubManager), "UpdatePersistent");
                if (m != null) m.Invoke(HubManager.main, null);
            }
            catch { }
        }

        /// <summary>
        /// Returns true if a part name is temporarily loaned by an active mission (Part Test or Rover).
        /// </summary>
        public static bool IsPartTemporarilyLoaned(string partName)
        {
            if (string.IsNullOrEmpty(partName)) return false;
            if (Base.worldBase == null || !Base.worldBase.IsCareer) return false;
            var list = GetUpgradesList(false);
            if (list == null) return false;

            foreach (MissionDef def in allMissions)
            {
                if (def.LoanPartNames == null || def.LoanPartNames.Length == 0) continue;
                if (!list.Contains(ActivePrefix + def.Id) || list.Contains(DonePrefix + def.Id)) continue;

                foreach (string loanName in def.LoanPartNames)
                {
                    if (string.Equals(loanName, partName, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        public static bool IsVariantTemporarilyLoaned(string variantId)
        {
            if (string.IsNullOrEmpty(variantId)) return false;
            string partName = TreeInjector.GetPartNameForVariantId(variantId);
            if (!string.IsNullOrEmpty(partName) && IsPartTemporarilyLoaned(partName))
                return true;

            int idx = variantId.IndexOf('_');
            if (idx > 0)
                return IsPartTemporarilyLoaned(variantId.Substring(0, idx));
            return false;
        }

        private static bool RocketMatchesBody(string bodyName, MissionDef def)
        {
            if (string.IsNullOrEmpty(bodyName) || def == null) return false;
            if (def.AllowedBodies != null && def.AllowedBodies.Length > 0)
            {
                foreach (string b in def.AllowedBodies)
                    if (string.Equals(b, bodyName, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }
            return string.Equals(def.TargetBody, bodyName, StringComparison.OrdinalIgnoreCase);
        }

        private static bool RocketHasAnyPart(Rocket rocket, string[] partNames)
        {
            if (partNames == null || partNames.Length == 0) return true;
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return false;

            foreach (Part p in rocket.partHolder.parts)
            {
                if (p == null || string.IsNullOrEmpty(p.name)) continue;
                foreach (string req in partNames)
                {
                    if (string.Equals(p.name, req, StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            return false;
        }

        private static int CountRoverWheels(Rocket rocket)
        {
            if (rocket == null || rocket.partHolder == null || rocket.partHolder.parts == null) return 0;
            int count = 0;
            foreach (Part p in rocket.partHolder.parts)
            {
                if (p == null || string.IsNullOrEmpty(p.name)) continue;
                if (p.name.IndexOf("Wheel", StringComparison.OrdinalIgnoreCase) >= 0)
                    count++;
            }
            return count;
        }

        private static bool CheckAtmoRequirement(Planet planet, Location loc, double agl, double speed, MissionAtmoRequirement req)
        {
            if (req == MissionAtmoRequirement.None) return true;
            if (planet == null || loc == null || !planet.HasAtmospherePhysics || !planet.IsInsideAtmosphere(loc.position))
                return false;
            if (ScienceSystem.IsGrounded(agl, speed)) return false;

            double minAgl = ScienceSystem.GetMinAtmoAltitude(planet);
            if (agl < minAgl) return false;
            if (req == MissionAtmoRequirement.AnyAtmo) return true;

            double upperSplit = ScienceSystem.GetUpperAtmoAltitude(planet);
            return req == MissionAtmoRequirement.Upper ? agl >= upperSplit : agl < upperSplit;
        }

        /// <summary>
        /// Safely inspects SFS Planet landmarks via reflection and falls back to a known target angle if absent.
        /// </summary>
        public static bool TryResolvePlanetLandmark(Planet planet, MissionDef def, out string resolvedName, out double angleDeg, out double toleranceDeg)
        {
            resolvedName = def != null && !string.IsNullOrEmpty(def.LandmarkDisplayName) ? def.LandmarkDisplayName : "Target Zone";
            angleDeg = def != null ? def.FallbackLandmarkAngleDeg : 0.0;
            toleranceDeg = 8.0;

            if (planet == null || def == null) return false;

            var discoveredNames = new List<string>();
            bool foundMatch = false;

            try
            {
                var candidates = new List<object>();

                // 1) Look for child Landmark MonoBehaviours on the planet GameObject
                foreach (Component comp in planet.GetComponentsInChildren<Component>(true))
                {
                    if (comp == null) continue;
                    string tn = comp.GetType().Name;
                    if (tn.IndexOf("Landmark", StringComparison.OrdinalIgnoreCase) >= 0)
                        candidates.Add(comp);
                }

                // 2) Inspect planet.landmarks or planet.data.landmarks fields/properties
                object lmSeq = planet.GetType().GetField("landmarks", AnyFlags)?.GetValue(planet)
                            ?? planet.GetType().GetProperty("landmarks", AnyFlags)?.GetValue(planet, null);
                if (lmSeq is IEnumerable seq1)
                {
                    foreach (object item in seq1)
                        if (item != null && !candidates.Contains(item)) candidates.Add(item);
                }

                if (planet.data != null)
                {
                    object dataSeq = planet.data.GetType().GetField("landmarks", AnyFlags)?.GetValue(planet.data)
                                  ?? planet.data.GetType().GetProperty("landmarks", AnyFlags)?.GetValue(planet.data, null);
                    if (dataSeq is IEnumerable seq2)
                    {
                        foreach (object item in seq2)
                            if (item != null && !candidates.Contains(item)) candidates.Add(item);
                    }
                }

                foreach (object item in candidates)
                {
                    string lmName = ExtractLandmarkName(item);
                    if (!string.IsNullOrEmpty(lmName) && !discoveredNames.Contains(lmName))
                        discoveredNames.Add(lmName);

                    if (foundMatch || string.IsNullOrEmpty(lmName) || def.LandmarkHints == null)
                        continue;

                    foreach (string hint in def.LandmarkHints)
                    {
                        if (!string.IsNullOrEmpty(hint) && lmName.IndexOf(hint, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            double lmAngle, lmTol;
                            if (TryExtractLandmarkAngle(item, out lmAngle, out lmTol))
                            {
                                resolvedName = lmName;
                                angleDeg = lmAngle;
                                toleranceDeg = lmTol;
                                foundMatch = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                CareerLog.Warn("Landmark reflection warning on " + planet.codeName + ": " + e.Message);
            }

            if (discoveredNames.Count > 0 && !string.IsNullOrEmpty(planet.codeName) && loggedLandmarksForPlanet.Add(planet.codeName))
                CareerLog.Info("Landmarks on " + planet.codeName + ": " + string.Join(", ", discoveredNames.ToArray()));

            return foundMatch;
        }

        private static string ExtractLandmarkName(object obj)
        {
            if (obj == null) return null;
            string s = TryGetStringMember(obj, "DisplayName")
                    ?? TryGetStringMember(obj, "displayName")
                    ?? TryGetStringMember(obj, "name")
                    ?? TryGetStringMember(obj, "title");
            if (!string.IsNullOrEmpty(s)) return s;

            object dataObj = obj.GetType().GetField("data", AnyFlags)?.GetValue(obj)
                          ?? obj.GetType().GetProperty("data", AnyFlags)?.GetValue(obj, null);
            if (dataObj != null)
            {
                return TryGetStringMember(dataObj, "DisplayName")
                    ?? TryGetStringMember(dataObj, "displayName")
                    ?? TryGetStringMember(dataObj, "name")
                    ?? TryGetStringMember(dataObj, "title");
            }
            return null;
        }

        private static string TryGetStringMember(object obj, string name)
        {
            if (obj == null) return null;
            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, AnyFlags);
            object val = f != null ? f.GetValue(obj) : t.GetProperty(name, AnyFlags)?.GetValue(obj, null);
            if (val == null) return null;
            if (val is string str) return str;

            // Support SFS TranslationVariable / Field wrappers via ToString()
            string txt = val.ToString();
            return !string.IsNullOrEmpty(txt) && txt != val.GetType().FullName ? txt : null;
        }

        private static bool TryExtractLandmarkAngle(object obj, out double angleDeg, out double toleranceDeg)
        {
            angleDeg = 0;
            toleranceDeg = 8.0;
            if (obj == null) return false;

            if (obj is Component comp && comp.transform != null)
            {
                Vector3 lp = comp.transform.localPosition;
                if (lp.sqrMagnitude > 0.01f)
                {
                    angleDeg = Math.Atan2(lp.y, lp.x) * (180.0 / Math.PI);
                    return true;
                }
            }

            object target = obj.GetType().GetField("data", AnyFlags)?.GetValue(obj)
                         ?? obj.GetType().GetProperty("data", AnyFlags)?.GetValue(obj, null)
                         ?? obj;

            double startA, endA;
            if (TryGetNumericMember(target, "startAngle", out startA) &&
                TryGetNumericMember(target, "endAngle", out endA))
            {
                angleDeg = (startA + endA) * 0.5;
                double span = Math.Abs(endA - startA);
                if (span > 1.0)
                    toleranceDeg = Math.Max(6.0, Math.Min(16.0, span * 0.65));
                return true;
            }

            double center;
            if (TryGetNumericMember(target, "Center", out center) ||
                TryGetNumericMember(target, "center", out center) ||
                TryGetNumericMember(target, "angle", out center))
            {
                angleDeg = center;
                return true;
            }

            return false;
        }

        private static bool TryGetNumericMember(object obj, string name, out double value)
        {
            value = 0;
            if (obj == null) return false;
            Type t = obj.GetType();
            FieldInfo f = t.GetField(name, AnyFlags);
            object raw = f != null ? f.GetValue(obj) : t.GetProperty(name, AnyFlags)?.GetValue(obj, null);
            if (raw == null) return false;
            try
            {
                value = Convert.ToDouble(raw, CultureInfo.InvariantCulture);
                return !double.IsNaN(value) && !double.IsInfinity(value);
            }
            catch
            {
                return false;
            }
        }

        private static double NormalizeSignedAngleDeg(double deg)
        {
            double a = ((deg + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
            return a;
        }

        public static bool IsConditionSatisfied(Rocket rocket, MissionDef def, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, out string statusLine)
        {
            statusLine = "";
            if (rocket == null || def == null || loc == null || loc.planet == null) return false;

            Planet planet = loc.planet;
            string body = string.IsNullOrEmpty(planet.codeName) ? planet.DisplayName : planet.codeName;

            if (!RocketMatchesBody(body, def))
            {
                statusLine = "Go to " + def.TargetBody;
                return false;
            }

            if (def.RequiredPartNames != null && def.RequiredPartNames.Length > 0 && !RocketHasAnyPart(rocket, def.RequiredPartNames))
            {
                statusLine = "Mount required test part";
                return false;
            }

            switch (def.Kind)
            {
                case MissionKind.SpeedReturn:
                {
                    bool atmoOk = CheckAtmoRequirement(planet, loc, agl, speed, def.AtmoReq);
                    bool spdOk = speed >= def.MinSpeed;
                    if (atmoOk && spdOk)
                    {
                        statusLine = "Speed reached! Return to Earth";
                        return true;
                    }
                    string zone = def.AtmoReq == MissionAtmoRequirement.Upper ? "Upper Atmo"
                                : (def.AtmoReq == MissionAtmoRequirement.Lower ? "Lower Atmo" : "Atmosphere");
                    statusLine = string.Format(CultureInfo.InvariantCulture, "{0}: {1:0}/{2:0} m/s",
                        atmoOk ? zone : ("Enter " + zone), speed, def.MinSpeed);
                    return false;
                }

                case MissionKind.PartTest:
                {
                    if (def.RequireLanded)
                    {
                        if (ScienceSystem.IsGrounded(agl, speed))
                        {
                            statusLine = "Ready! Click Run Test";
                            return true;
                        }
                        statusLine = "Land on " + def.TargetBody;
                        return false;
                    }
                    if (def.RequireOrbit)
                    {
                        if (inOrbit)
                        {
                            statusLine = "In Orbit! Click Run Test";
                            return true;
                        }
                        statusLine = "Achieve " + def.TargetBody + " Orbit";
                        return false;
                    }
                    if (def.AtmoReq != MissionAtmoRequirement.None)
                    {
                        bool atmoOk = CheckAtmoRequirement(planet, loc, agl, speed, def.AtmoReq);
                        bool spdOk = def.MinSpeed <= 0 || speed >= def.MinSpeed;
                        if (atmoOk && spdOk)
                        {
                            statusLine = "Test Ready! Click Run Test";
                            return true;
                        }
                        if (!atmoOk)
                            statusLine = def.AtmoReq == MissionAtmoRequirement.Upper ? "Enter Upper Atmosphere" : "Enter Lower Atmosphere (>= 5 km)";
                        else
                            statusLine = string.Format(CultureInfo.InvariantCulture, "Speed {0:0}/{1:0} m/s", speed, def.MinSpeed);
                        return false;
                    }
                    if (def.MinAglMeters > 0)
                    {
                        if (agl >= def.MinAglMeters && (!planet.HasAtmospherePhysics || !planet.IsInsideAtmosphere(loc.position)))
                        {
                            statusLine = "In Space! Click Run Test";
                            return true;
                        }
                        statusLine = string.Format(CultureInfo.InvariantCulture, "Alt {0:0.#}/{1:0.#} km", agl / 1000.0, def.MinAglMeters / 1000.0);
                        return false;
                    }
                    return false;
                }

                case MissionKind.AltitudeOrOrbit:
                {
                    if (def.RequireOrbit)
                    {
                        if (!inOrbit)
                        {
                            statusLine = "Enter stable " + def.TargetBody + " orbit";
                            return false;
                        }
                        if (def.MinApoapsisBonusMeters > 0)
                        {
                            bool ok;
                            Orbit orbit = Orbit.TryCreateOrbit(loc, false, false, out ok);
                            double reqApo = planet.Radius + def.MinApoapsisBonusMeters;
                            if (!ok || orbit == null || orbit.apoapsis < reqApo)
                            {
                                double curApoKm = ok && orbit != null ? (orbit.apoapsis - planet.Radius) / 1000.0 : 0.0;
                                statusLine = string.Format(CultureInfo.InvariantCulture, "Apoapsis {0:0}/{1:0} km", curApoKm, def.MinApoapsisBonusMeters / 1000.0);
                                return false;
                            }
                        }
                        statusLine = "Orbit achieved!";
                        return true;
                    }
                    if (def.MinAglMeters > 0)
                    {
                        if (agl >= def.MinAglMeters)
                        {
                            statusLine = "Altitude reached!";
                            return true;
                        }
                        statusLine = string.Format(CultureInfo.InvariantCulture, "Alt {0:0.#}/{1:0.#} km", agl / 1000.0, def.MinAglMeters / 1000.0);
                        return false;
                    }
                    return false;
                }

                case MissionKind.RoverDrive:
                {
                    int wheels = CountRoverWheels(rocket);
                    if (wheels < 2)
                    {
                        statusLine = "Needs >= 2 Rover Wheels";
                        return false;
                    }
                    double done = GetProgressMeters(def.Id);
                    if (done >= def.TargetDriveMeters)
                    {
                        statusLine = "Drive Complete!";
                        return true;
                    }
                    statusLine = string.Format(CultureInfo.InvariantCulture, "Driven {0:0}/{1:0} m", done, def.TargetDriveMeters);
                    return false;
                }

                case MissionKind.LandmarkLanding:
                {
                    string lmName;
                    double targetAngleDeg, tolDeg;
                    TryResolvePlanetLandmark(planet, def, out lmName, out targetAngleDeg, out tolDeg);

                    double curAngleDeg = Math.Atan2(loc.position.y, loc.position.x) * (180.0 / Math.PI);
                    double diff = NormalizeSignedAngleDeg(targetAngleDeg - curAngleDeg);
                    double absDiff = Math.Abs(diff);

                    if (settledLanded && absDiff <= tolDeg)
                    {
                        statusLine = "Landed at " + lmName + "!";
                        return true;
                    }

                    if (absDiff <= tolDeg)
                        statusLine = "Over " + lmName + " — Land safely!";
                    else
                        statusLine = string.Format(CultureInfo.InvariantCulture, "{0}: {1:0.#}° {2}",
                            lmName, absDiff, diff > 0 ? "CCW" : "CW");
                    return false;
                }

                case MissionKind.SampleOrSurveyReturn:
                {
                    if (def.RequireLanded)
                    {
                        if (settledLanded)
                        {
                            statusLine = "Sample collected! Return to Earth";
                            return true;
                        }
                        statusLine = "Land on " + (def.AllowedBodies != null ? string.Join("/", def.AllowedBodies) : def.TargetBody);
                        return false;
                    }
                    if (def.RequireOrbit)
                    {
                        if (inOrbit)
                        {
                            statusLine = "Telemetry recorded! Return to Earth";
                            return true;
                        }
                        statusLine = "Orbit " + (def.AllowedBodies != null ? string.Join("/", def.AllowedBodies) : def.TargetBody);
                        return false;
                    }
                    return false;
                }
            }
            return false;
        }

        public static void TickRocket(Rocket rocket, List<Part> pods, string body, Location loc, double agl, double speed, bool inOrbit, bool settledLanded, bool isActive, float dt)
        {
            if (rocket == null || pods == null || pods.Count == 0 || loc == null || loc.planet == null) return;
            var activeMissions = GetActiveMissions();
            if (activeMissions.Count == 0) return;

            bool isEarth = string.Equals(body, "Earth", StringComparison.OrdinalIgnoreCase);

            foreach (MissionDef def in activeMissions)
            {
                // Update Rover odometer first if grounded with >= 2 wheels on target body
                if (def.Kind == MissionKind.RoverDrive && RocketMatchesBody(body, def))
                {
                    UpdateRoverOdometer(rocket, def, loc, agl, speed);
                }

                string statusLine;
                bool ok = IsConditionSatisfied(rocket, def, loc, agl, speed, inOrbit, settledLanded, out statusLine);
                if (!ok) continue;

                if (def.IsPartTest)
                {
                    string rKey = rocket.GetInstanceID() + "|" + def.Id;
                    if (isActive && notifiedReadyTestKeys.Add(rKey) && MsgDrawer.main != null)
                    {
                        CareerAudio.PlaySuccess();
                        MsgDrawer.main.Log("Part Test Ready (" + def.Title + ")! Click 'Run Test' in Career HUD.");
                    }
                    continue;
                }

                if (def.RequiresReturnToEarth)
                {
                    string token = "mis:" + def.Id;
                    if (!PodLedger.RocketHasToken(rocket, token))
                    {
                        PodLedger.GrantTokenToPodsPublic(pods, token);
                        if (isActive && MsgDrawer.main != null)
                        {
                            CareerAudio.PlaySuccess();
                            MsgDrawer.main.Log("Mission Objective Complete: " + def.Title + " — Return safely to Earth!");
                        }
                    }

                    // If rocket is already safely landed back on Earth after departing launchpad, pay now!
                    if (isEarth && settledLanded && PodLedger.HasDepartedLaunchpad(rocket))
                    {
                        CompleteMissionAndPay(def, rocket, isActive);
                    }
                }
                else
                {
                    CompleteMissionAndPay(def, rocket, isActive);
                }
            }

            // Also check any pending return tokens already onboard if the vessel is settled on Earth after flight
            if (isEarth && settledLanded && PodLedger.HasDepartedLaunchpad(rocket))
            {
                AwardReturnedMissionTokens(rocket, isActive);
            }
        }

        private static void UpdateRoverOdometer(Rocket rocket, MissionDef def, Location loc, double agl, double speed)
        {
            if (CountRoverWheels(rocket) < 2) return;
            if (agl > 12.0 || speed > 45.0) return;

            string key = rocket.GetInstanceID() + "|" + def.Id;
            Double2 curPos = loc.position;
            Double2 prevPos;
            if (!lastRoverPosByRocketAndMission.TryGetValue(key, out prevPos))
            {
                lastRoverPosByRocketAndMission[key] = curPos;
                return;
            }

            double stepDist = (curPos - prevPos).magnitude;
            lastRoverPosByRocketAndMission[key] = curPos;

            // Ignore unrealistic teleport jumps (e.g. quickload or large warp jump) and micro-jitter while parked
            if (stepDist < 0.35 || stepDist > 120.0) return;

            double curStored = GetProgressMeters(def.Id);
            double buffered;
            pendingProgressSaveBuffer.TryGetValue(def.Id, out buffered);
            double nextTotal = Math.Min(def.TargetDriveMeters, Math.Max(curStored, buffered) + stepDist);
            pendingProgressSaveBuffer[def.Id] = nextTotal;

            if (nextTotal >= def.TargetDriveMeters || nextTotal - curStored >= 15.0)
            {
                SetProgressMeters(def.Id, nextTotal);
            }
        }

        public static bool TryGetReadyPartTest(Rocket rocket, out MissionDef readyMission)
        {
            readyMission = null;
            if (rocket == null || !ScienceSystem.HasValidControl(rocket) || rocket.location == null) return false;
            Location loc = rocket.location.Value;
            if (loc == null || loc.planet == null) return false;

            double agl = ScienceSystem.GetAgl(loc);
            double speed = loc.velocity.magnitude;
            bool settled = ScienceSystem.IsGrounded(agl, speed);
            bool inOrbit = false;
            bool ok;
            Orbit orbit = Orbit.TryCreateOrbit(loc, false, false, out ok);
            if (ok && orbit != null && orbit.pathType != PathType.Escape && orbit.pathType != PathType.Encounter)
            {
                double safeRadius = loc.planet.Radius + (loc.planet.HasAtmospherePhysics ? loc.planet.AtmosphereHeightPhysics : 0.0);
                if (orbit.periapsis >= safeRadius) inOrbit = true;
            }

            foreach (MissionDef def in GetActiveMissions())
            {
                if (!def.IsPartTest) continue;
                string dummy;
                if (IsConditionSatisfied(rocket, def, loc, agl, speed, inOrbit, settled, out dummy))
                {
                    readyMission = def;
                    return true;
                }
            }
            return false;
        }

        public static bool TryRunActivePartTest(Rocket rocket, out string message)
        {
            MissionDef ready;
            if (!TryGetReadyPartTest(rocket, out ready) || ready == null)
            {
                message = "No active part test ready on this vessel.";
                return false;
            }

            CompleteMissionAndPay(ready, rocket, notify: false);
            message = string.Format("Part Test Complete: {0} (+{1})", ready.Title, CareerEconomy.FormatFunds(ready.RewardK));
            return true;
        }

        public static void AwardReturnedMissionTokens(Rocket rocket, bool notify)
        {
            if (rocket == null || !ScienceSystem.HasValidControl(rocket)) return;
            foreach (string id in PodLedger.ConsumeTokensWithPrefix(rocket, "mis:"))
            {
                MissionDef def = GetById(id);
                if (def != null && IsActive(def.Id) && !IsCompleted(def.Id))
                    CompleteMissionAndPay(def, rocket, notify);
            }
        }

        public static double PreviewReturnedMissionFundsK(Rocket rocket, out int count, List<string> lines)
        {
            count = 0;
            double totalK = 0;
            if (rocket == null || !ScienceSystem.HasValidControl(rocket)) return 0;

            foreach (MissionDef def in GetActiveMissions())
            {
                if (!def.RequiresReturnToEarth) continue;
                if (PodLedger.RocketHasToken(rocket, "mis:" + def.Id))
                {
                    totalK += def.RewardK;
                    count++;
                    if (lines != null)
                        lines.Add(string.Format("Contract Complete: {0} -> +{1}", def.Title, CareerEconomy.FormatFunds(def.RewardK)));
                }
            }
            return totalK;
        }

        private static void CompleteMissionAndPay(MissionDef def, Rocket rocket, bool notify)
        {
            if (def == null) return;
            var list = GetUpgradesList(true);
            if (list == null) return;
            if (list.Contains(DonePrefix + def.Id)) return;

            list.RemoveAll(s => s == ActivePrefix + def.Id || (s != null && s.StartsWith(ProgPrefix + def.Id + ":", StringComparison.Ordinal)));
            list.Add(DonePrefix + def.Id);
            pendingProgressSaveBuffer.Remove(def.Id);
            if (rocket != null)
                PodLedger.ConsumeTokensWithPrefix(rocket, "mis:" + def.Id);

            if (def.RewardK > 0 && CareerState.main != null)
                CareerState.main.RewardFunds(def.RewardK);

            string msg = string.Format("Mission Complete: {0} (+{1})", def.Title, CareerEconomy.FormatFunds(def.RewardK));
            CareerLog.Info(msg);
            if (notify && MsgDrawer.main != null)
            {
                CareerAudio.PlaySuccess();
                MsgDrawer.main.Log(msg);
            }
        }

        public static string GetHudStatusText(Rocket rocket)
        {
            var active = GetActiveMissions();
            if (active.Count == 0)
                return "Missions: None active (Open Hub -> Missions)";

            MissionDef first = active[0];
            if (rocket == null || rocket.location == null || rocket.location.Value == null || rocket.location.Value.planet == null)
                return string.Format("Mission ({0}/{1}): {2}", active.Count, MaxActiveMissions, first.Title);

            Location loc = rocket.location.Value;
            double agl = ScienceSystem.GetAgl(loc);
            double speed = loc.velocity.magnitude;
            bool settled = ScienceSystem.IsGrounded(agl, speed);
            bool inOrbit = false;
            bool ok;
            Orbit orbit = Orbit.TryCreateOrbit(loc, false, false, out ok);
            if (ok && orbit != null && orbit.pathType != PathType.Escape && orbit.pathType != PathType.Encounter)
            {
                double safeRadius = loc.planet.Radius + (loc.planet.HasAtmospherePhysics ? loc.planet.AtmosphereHeightPhysics : 0.0);
                if (orbit.periapsis >= safeRadius) inOrbit = true;
            }

            // Prefer showing a ready part test or a mission relevant to current planet
            MissionDef chosen = first;
            string chosenStatus = "";
            foreach (MissionDef m in active)
            {
                string st;
                bool cond = IsConditionSatisfied(rocket, m, loc, agl, speed, inOrbit, settled, out st);
                if (m.IsPartTest && cond)
                {
                    chosen = m;
                    chosenStatus = st;
                    break;
                }
                string body = string.IsNullOrEmpty(loc.planet.codeName) ? loc.planet.DisplayName : loc.planet.codeName;
                if (RocketMatchesBody(body, m))
                {
                    chosen = m;
                    chosenStatus = st;
                }
            }

            if (string.IsNullOrEmpty(chosenStatus))
                IsConditionSatisfied(rocket, chosen, loc, agl, speed, inOrbit, settled, out chosenStatus);

            if (chosen.RequiresReturnToEarth && PodLedger.RocketHasToken(rocket, "mis:" + chosen.Id))
                chosenStatus = "Objective Done — Return to Earth!";

            if (chosen.Kind == MissionKind.RoverDrive)
            {
                double curM = Math.Max(GetProgressMeters(chosen.Id),
                    pendingProgressSaveBuffer.TryGetValue(chosen.Id, out double buf) ? buf : 0.0);
                if (CountRoverWheels(rocket) >= 2 && RocketMatchesBody(string.IsNullOrEmpty(loc.planet.codeName) ? loc.planet.DisplayName : loc.planet.codeName, chosen))
                    chosenStatus = string.Format(CultureInfo.InvariantCulture, "Driven {0:0}/{1:0} m", curM, chosen.TargetDriveMeters);
            }

            return string.Format("{0}: {1}", chosen.Title, string.IsNullOrEmpty(chosenStatus) ? chosen.ObjectiveSummary : chosenStatus);
        }
    }
}
