namespace DxMessaging.Tests.Runtime.OpenLoop
{
    using System;
    using System.Globalization;
    using NUnit.Framework;

    /// <summary>
    /// Synthetic paired-log-ratio calibration controls for the #510 analysis rule. The controls
    /// validate false-positive, power, boundary, bias and precision behavior of the estimator;
    /// they do not use native IL2CPP observations and do not claim host variance is calibrated.
    /// </summary>
    public sealed class CalibrationControlTests
    {
        private const int Repeats = 400;
        private const int Pairs = 96;
        private const double Noise = 0.10;
        private const double OneSidedT = 1.661052;
        private const double TwoSidedT95Df95 = 1.9852510035054762;
        private const int Seed = 0x5100510;

        [Test]
        public void PairedLogRatioLowerBoundControlsAaAndKnownEffects()
        {
            Random random = new(Seed);
            int falsePositive = 0;
            int power3 = 0;
            int power5 = 0;
            int power10 = 0;

            for (int repeat = 0; repeat < Repeats; ++repeat)
            {
                if (LowerBoundExcludesOne(Measure(random, 1.0)))
                {
                    ++falsePositive;
                }
                if (LowerBoundExcludesOne(Measure(random, 1.03)))
                {
                    ++power3;
                }
                if (LowerBoundExcludesOne(Measure(random, 1.05)))
                {
                    ++power5;
                }
                if (LowerBoundExcludesOne(Measure(random, 1.10)))
                {
                    ++power10;
                }
            }

            double falsePositiveRate = falsePositive / (double)Repeats;
            double power3Rate = power3 / (double)Repeats;
            double power5Rate = power5 / (double)Repeats;
            double power10Rate = power10 / (double)Repeats;
            TestContext.Out.WriteLine(
                "DXM_CALIBRATION_CONTROLS_V1 repeats="
                    + Repeats.ToString(CultureInfo.InvariantCulture)
                    + " pairs="
                    + Pairs.ToString(CultureInfo.InvariantCulture)
                    + " noise="
                    + Noise.ToString("0.00", CultureInfo.InvariantCulture)
                    + " falsePositiveRate="
                    + falsePositiveRate.ToString("0.000", CultureInfo.InvariantCulture)
                    + " power3="
                    + power3Rate.ToString("0.000", CultureInfo.InvariantCulture)
                    + " power5="
                    + power5Rate.ToString("0.000", CultureInfo.InvariantCulture)
                    + " power10="
                    + power10Rate.ToString("0.000", CultureInfo.InvariantCulture)
            );

            Assert.That(falsePositiveRate, Is.LessThanOrEqualTo(0.08), "A/A false-positive rate");
            Assert.That(power3Rate, Is.GreaterThanOrEqualTo(0.50), "+3% boundary power");
            Assert.That(power5Rate, Is.GreaterThanOrEqualTo(0.75), "+5% target power");
            Assert.That(power10Rate, Is.GreaterThanOrEqualTo(0.98), "+10% target power");
        }

        [Test]
        public void PairedLogRatioPointEstimateIsUnbiasedAndMatchesModelPrecision()
        {
            Random random = new(Seed);
            double sum = 0;
            double sumSquares = 0;
            double halfWidthSum = 0;
            for (int repeat = 0; repeat < Repeats; ++repeat)
            {
                double estimate = MeasurePoint(random, 1.0, out double standardError);
                sum += estimate;
                sumSquares += estimate * estimate;
                halfWidthSum += TwoSidedT95Df95 * standardError;
            }

            double mean = sum / Repeats;
            double variance = Math.Max(0, (sumSquares - Repeats * mean * mean) / (Repeats - 1));
            double estimateSd = Math.Sqrt(variance);
            double monteCarloStandardError = estimateSd / Math.Sqrt(Repeats);
            double meanHalfWidth = halfWidthSum / Repeats;
            double expectedSd = Noise * Math.Sqrt(2.0 / Pairs);
            double expectedHalfWidth = TwoSidedT95Df95 * expectedSd;
            TestContext.Out.WriteLine(
                "DXM_CALIBRATION_BIAS_V1 repeats="
                    + Repeats.ToString(CultureInfo.InvariantCulture)
                    + " pairs="
                    + Pairs.ToString(CultureInfo.InvariantCulture)
                    + " biasLog="
                    + mean.ToString("0.000000", CultureInfo.InvariantCulture)
                    + " monteCarloStandardError="
                    + monteCarloStandardError.ToString("0.000000", CultureInfo.InvariantCulture)
                    + " estimateSd="
                    + estimateSd.ToString("0.000000", CultureInfo.InvariantCulture)
                    + " expectedSd="
                    + expectedSd.ToString("0.000000", CultureInfo.InvariantCulture)
                    + " meanHalfWidth95="
                    + meanHalfWidth.ToString("0.000000", CultureInfo.InvariantCulture)
                    + " expectedHalfWidth95="
                    + expectedHalfWidth.ToString("0.000000", CultureInfo.InvariantCulture)
            );

            Assert.That(Math.Abs(mean), Is.LessThanOrEqualTo(4 * monteCarloStandardError), "A/A bias must stay within four Monte Carlo standard errors");
            Assert.That(estimateSd, Is.EqualTo(expectedSd).Within(0.15 * expectedSd), "Estimate precision must match the paired-noise model");
            Assert.That(meanHalfWidth, Is.EqualTo(expectedHalfWidth).Within(0.15 * expectedHalfWidth), "Mean interval half-width must match the paired-noise model");
        }

        private static double Measure(Random random, double effect)
        {
            double mean = MeasurePoint(random, effect, out double standardError);
            return mean - OneSidedT * standardError;
        }

        private static double MeasurePoint(Random random, double effect, out double standardError)
        {
            double sum = 0;
            double sumSquares = 0;
            double effectLog = Math.Log(effect);
            for (int pair = 0; pair < Pairs; ++pair)
            {
                double first = NextNormal(random) * Noise;
                double second = effectLog + NextNormal(random) * Noise;
                double difference = second - first;
                sum += difference;
                sumSquares += difference * difference;
            }
            double mean = sum / Pairs;
            double variance = Math.Max(0, (sumSquares - Pairs * mean * mean) / (Pairs - 1));
            standardError = Math.Sqrt(variance / Pairs);
            return mean;
        }

        private static bool LowerBoundExcludesOne(double lowerBound)
        {
            return 0 < lowerBound;
        }

        private static double NextNormal(Random random)
        {
            double first = 1.0 - random.NextDouble();
            double second = 1.0 - random.NextDouble();
            return Math.Sqrt(-2.0 * Math.Log(first)) * Math.Cos(2.0 * Math.PI * second);
        }
    }
}
