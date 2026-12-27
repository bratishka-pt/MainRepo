using System;

namespace ColonyPrototype
{
    public sealed partial class ColonyLogistics
    {
        internal void UpdateHomes()
        {
            foreach (Walker w in walkers)
            {
                ColonyPerson p = w.Person;
                if (p.Serving || p.job != ColonyJob.Idle) continue;
                ColonyBuilding home = p.home == CityGrid.Ship ? null : CityGrid.Site(state, p.home);
                if (w.JobSite == home) continue;
                w.JobSite = home;
                w.AtAssignment = false;
                w.Goal = InvalidKey;
            }
        }

        private void LeaveVehicle(Walker w)
        {
            w.Person.riding = 0;
            w.Cell = Pack((int)Math.Round(w.Person.x), (int)Math.Round(w.Person.z));
            w.Goal = InvalidKey;
            w.Steps.Clear();
            w.Route.Clear();
            w.RouteRevision = -1;
            w.DistanceCredit = 0;
            w.Waited = 0;
            w.AtAssignment = false;
        }

        internal void UnloadLine(CityLine l)
        {
            foreach (Walker w in walkers)
                if (w.Person.riding == l.id) LeaveVehicle(w);
            l.riders = 0;
        }

        private bool AdvanceVehicles(float seconds)
        {
            bool moved = false;
            foreach (CityLine l in state.city.lines)
            {
                if (!l.Vehicle) continue;
                if (!l.Running)
                {
                    if (l.riders > 0) UnloadLine(l);
                    continue;
                }
                moved = true;
                if (l.dwell > 0)
                {
                    l.dwell = Math.Max(0, l.dwell - seconds);
                    continue;
                }
                float speed = l.Speed(state);
                float shift = speed * GetSpeedMultiplier(l.X, l.Z) * seconds;
                l.progress = Math.Clamp(l.progress + (l.reverse ? -shift : shift), 0, l.Length);
                bool arrived = l.reverse ? l.progress <= 0 : l.progress >= l.Length;
                l.riders = 0;
                bool productive = false;
                foreach (Walker w in walkers)
                {
                    if (w.Person.riding != l.id) continue;
                    w.Person.x = l.X;
                    w.Person.z = l.Z;
                    w.Cell = Pack((int)Math.Round(l.X), (int)Math.Round(l.Z));
                    if (arrived)
                    {
                        l.completedRides++;
                        if (l.kind == ServiceKind.Freight) l.carriedUnits += w.Person.cargo;
                        if (l.kind == ServiceKind.Passenger || w.Person.cargo > 0) productive = true;
                        LeaveVehicle(w);
                    }
                    else l.riders++;
                }
                if (!arrived) continue;
                l.reverse = !l.reverse;
                l.journeys++;
                if (productive) l.productiveTrips++;
                l.dwell = 1.4f;
            }
            return moved;
        }

        private bool TryBoard(Walker w, float seconds)
        {
            if (w.EscapingDust || w.Threshold != null || w.Person.riding > 0 || state.city.lines.Count == 0) return false;
            bool freight = IsCourier(w.Person.job);
            int x = UnpackX(w.Cell), z = UnpackZ(w.Cell);
            int gx = UnpackX(w.Goal), gz = UnpackZ(w.Goal);
            int walk = Heuristic(x, z, gx, gz);
            if (walk < 4) return false;
            float wait = float.MaxValue;
            foreach (CityLine l in state.city.lines)
            {
                if (!l.Running || l.kind != (freight ? ServiceKind.Freight : ServiceKind.Passenger) || !l.CanBoard(w.Person)) continue;
                int first = 0, last = l.Length * 2;
                if (Heuristic(x, z, l.cells[first], l.cells[first + 1]) > 1)
                {
                    if (Heuristic(x, z, l.cells[last], l.cells[last + 1]) > 1) continue;
                    first = last;
                    last = 0;
                }
                int remaining = Heuristic(l.cells[last], l.cells[last + 1], gx, gz);
                if (remaining + 3 >= walk || l.Length > (walk - remaining) * 2) continue;
                bool stopsHere = first == 0 ? !l.reverse && l.progress == 0 : l.reverse && l.progress == l.Length;
                if (stopsHere && l.dwell > 0 && l.riders < l.Capacity)
                {
                    w.Person.riding = l.id;
                    w.Waited = 0;
                    w.AtAssignment = false;
                    w.DistanceCredit = 0;
                    w.Person.x = l.X;
                    w.Person.z = l.Z;
                    l.riders++;
                    return true;
                }
                bool approaching = first == 0 ? l.reverse : !l.reverse;
                if (approaching && !entranceNodes.Contains(w.Node))
                    wait = Math.Min(wait, Math.Abs(l.progress - first / 2f) / l.Speed(state) + l.dwell);
            }
            // Continue on foot if waiting for a ride would take longer.
            if (wait >= Math.Min(4f, walk / 7f)) { w.Waited = 0; return false; }
            if (w.Waited >= 4f) return false;
            w.Waited += seconds;
            return true;
        }
    }
}
