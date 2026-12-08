using System;
using System.Collections.Generic;

namespace EliteBioRadar
{
    // Fuel per hop along the plotted route, for the Destination tab: what each jump will burn, and the last scoopable star
    // reachable on the fuel aboard before a jump the tank cannot pay for.
    public static class RouteFuel
    {
        public sealed class Plan
        {
            public double?[] Need = Array.Empty<double?>();   // fuel (t) per route row; null for rows already flown, or when the drive is unknown
            public bool Known;                                // fuel and drive both known, so warnings can be trusted
            public int LastFuelIndex = -1;                    // row of the last fuel star; -1 when the tank covers the route or none is reachable
            public bool Stranded;                             // the tank runs short with no scoopable star on the way
        }

        // One jump's fuel by the game's FSD formula. The mass counts the fuel aboard; a Guardian booster shortens the distance the drive has to pay for.
        // A jump longer than the drive can make, leaving a neutron star or white dwarf, is a supercharged one.
        public static double JumpCost(DestinationInfo d, double distanceLy, double mainFuel, string fromStarClass = "")
        {
            double mass = d.UnladenMass + mainFuel + d.FuelReservoir + d.CargoTons;
            if (mass <= 0 || d.FsdOptimalMass <= 0 || d.FsdFuelMul <= 0 || d.FsdFuelPower <= 0) return 0;
            double baseRange = d.FsdOptimalMass * Math.Pow(d.FsdMaxFuelPerJump / d.FsdFuelMul, 1.0 / d.FsdFuelPower) / mass;
            double range = baseRange + d.GuardianBoosterBonusLy;
            if (distanceLy > range * 1.001)
            {
                if (fromStarClass == "N") distanceLy /= 4.0;
                else if (fromStarClass.StartsWith("D", StringComparison.Ordinal)) distanceLy /= 1.5;
            }
            double paid = range > 0 ? distanceLy * baseRange / range : distanceLy;
            double cost = d.FsdFuelMul * Math.Pow(paid * mass / d.FsdOptimalMass, d.FsdFuelPower);
            return d.FsdMaxFuelPerJump > 0 ? Math.Min(cost, d.FsdMaxFuelPerJump) : cost;
        }

        // here = the route row of the system the ship is in
        public static Plan Build(IReadOnlyList<RouteHop> route, int here, DestinationInfo d, Func<string, bool> scoopable)
        {
            var plan = new Plan { Need = new double?[route.Count] };
            if (d.UnladenMass <= 0 || d.FsdOptimalMass <= 0 || d.FsdFuelMul <= 0 || here < 0 || here >= route.Count) return plan;
            plan.Known = d.FuelKnown;
            double tank = d.FuelKnown ? d.FuelMain : d.FuelCapacityMain;
            int dry = -1;
            for (int i = here + 1; i < route.Count; i++)
            {
                if (route[i].DistanceFromPrevLy <= 0) continue;
                double cost = JumpCost(d, route[i].DistanceFromPrevLy, tank, route[i - 1].StarClass);
                plan.Need[i] = cost;
                if (cost > tank + 0.001)
                {
                    if (dry < 0) dry = i;
                    tank = d.FuelCapacityMain;   // later rows assume a refill
                }
                tank = Math.Max(0, tank - cost);
            }
            if (!plan.Known || dry < 0) return plan;
            for (int j = dry - 1; j >= here && plan.LastFuelIndex < 0; j--)
                if (scoopable(route[j].StarClass)) plan.LastFuelIndex = j;
            plan.Stranded = plan.LastFuelIndex < 0;
            return plan;
        }
    }
}
