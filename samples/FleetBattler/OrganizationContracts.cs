namespace FleetBattler;

// Contracts the belt organizations put to Sol, from organizations.json's "contracts" row. Left alone, an organization's
// stores fill to the brim within a couple of campaign years and its week stops mattering; contracts turn those swings
// into choices on Sol's decisions list. A store near full becomes a surplus lot sold cheap, a hungry or short store a
// request that pays over the odds and earns standing, and accounts near full a bounty for surveying a world the
// organization wants. Each contract keeps the exchange's rule that what changes hands leaves one store and arrives in
// another: the lot's units and the request's or bounty's energy come off the organization's books when it is posted and
// go back if it lapses. Contracts wait until Sol has met the organization, so none names a place Sol has never been.
internal sealed partial class FleetSimulation {
    internal static ContractTable Contracts => Belt.Contracts;

    internal bool ContractsActive => OrganizationsActive && Orgs.Week >= Contracts.StartWeek;
    internal int ContractsTaken => _orgs.ContractsTaken;
    internal int ContractsPaid => _orgs.ContractsPaid;
    internal int ContractsLapsed => _orgs.ContractsLapsed;

    internal OrganizationContract Contract( int org, ContractKind kind ) =>
        (uint)org < OrganizationCount && kind != ContractKind.None ? Orgs.Contracts[OrganizationStore.ContractSlot( org, kind )] : default;

    // The energy one unit of commodity is worth at the exchange's mid price this week.
    private int ContractPrice( Commodity commodity, int units, int percent ) =>
        Math.Max( 1, (int)((long)MidLot( commodity ) * units * percent / (100L * Belt.Lot)) );

    // One week of contracts: pays finished bounties, lets lapsed ones go back to their owners, then posts new ones.
    private void SettleContracts( ) {
        if ( Contracts.StartWeek == int.MaxValue ) return;
        for ( int org = 0; org < OrganizationCount; ++org ) {
            for ( var kind = ContractKind.Surplus; kind <= ContractKind.Bounty; ++kind ) {
                ref var deal = ref _orgs.Contracts[OrganizationStore.ContractSlot( org, kind )];
                if ( deal.Kind == ContractKind.None ) continue;
                if ( kind == ContractKind.Bounty && deal.Accepted && Planet( deal.Body ).Surveyed ) {
                    PayBounty( org, ref deal );
                    continue;
                }
                if ( Tick >= deal.Expires || kind == ContractKind.Bounty && !deal.Accepted && Planet( deal.Body ).Surveyed ) {
                    Withdraw( org, ref deal );
                    ++_orgs.ContractsLapsed;
                }
            }
        }
        if ( !ContractsActive ) return;
        for ( int org = 0; org < OrganizationCount; ++org ) {
            if ( !MetOrganization( org ) ) continue;
            PostSurplus( org );
            PostShortfall( org );
            PostBounty( org );
        }
    }

    // A store at surplusPercent of its room offers surplusShare of that room to Sol at surplusPrice of the mid price.
    private void PostSurplus( int org ) {
        ref var deal = ref _orgs.Contracts[OrganizationStore.ContractSlot( org, ContractKind.Surplus )];
        if ( deal.Kind != ContractKind.None ) return;
        var table = Contracts;
        var charter = Belt.Charters[org];
        for ( int c = 0; c < OrganizationTable.CommodityCount; ++c ) {
            int room = charter.Storage[c];
            ref int stock = ref _orgs.Stock[org * OrganizationTable.CommodityCount + c];
            if ( room <= 0 || stock * 100L < (long)room * table.SurplusPercent ) continue;
            int units = Math.Min( stock, Math.Max( 1, room * table.SurplusShare / 100 ) );
            stock -= units;
            deal = new( ContractKind.Surplus, (Commodity)c, units, ContractPrice( (Commodity)c, units, table.SurplusPrice ), 0, -1,
                Tick + table.OfferWeeks * ProductionInterval, ++_orgs.ContractSerial );
            return;
        }
    }

    // Hungry people, or a store under half its reserve that the other organization cannot fill, become a request to Sol.
    private void PostShortfall( int org ) {
        ref var deal = ref _orgs.Contracts[OrganizationStore.ContractSlot( org, ContractKind.Shortfall )];
        if ( deal.Kind != ContractKind.None ) return;
        var table = Contracts;
        var charter = Belt.Charters[org];
        for ( int c = 0; c < OrganizationTable.CommodityCount; ++c ) {
            var commodity = (Commodity)c;
            int use = charter.Use[c], stock = OrganizationStock( org, commodity );
            bool hungry = commodity == Commodity.Food && _orgs.Hungry[org] > 0;
            bool short_ = use > 0 && stock * 2 < use * Belt.ReserveWeeks && OrganizationSurplus( 1 - org, commodity ) < use;
            if ( !hungry && !short_ ) continue;
            int units = Math.Min( use * table.ShortfallWeeks, OrganizationSpace( org, commodity ) );
            int energy = Math.Min( ContractPrice( commodity, units, table.ShortfallPrice ), _orgs.Energy[org] );
            if ( units <= 0 || energy <= 0 ) continue;
            _orgs.Energy[org] -= energy;
            deal = new( ContractKind.Shortfall, commodity, units, energy, table.ShortfallStanding, -1,
                Tick + table.OfferWeeks * ProductionInterval, ++_orgs.ContractSerial );
            return;
        }
    }

    // Accounts at bountyPercent of their room pay for a Sol survey of the first prospect nobody has surveyed or taken.
    private void PostBounty( int org ) {
        ref var deal = ref _orgs.Contracts[OrganizationStore.ContractSlot( org, ContractKind.Bounty )];
        if ( deal.Kind != ContractKind.None ) return;
        var table = Contracts;
        var charter = Belt.Charters[org];
        if ( _orgs.Energy[org] * 100L < (long)charter.EnergyStorage * table.BountyPercent || _orgs.Energy[org] < table.BountyEnergy ) return;
        foreach ( int body in charter.Prospects ) {
            if ( body >= _bodyStore.Poses.Length || Planet( body ).Surveyed || OrganizationOwning( body ) >= 0 ) continue;
            _orgs.Energy[org] -= table.BountyEnergy;
            deal = new( ContractKind.Bounty, Commodity.Food, 0, table.BountyEnergy, table.BountyStanding, body,
                Tick + table.BountyWeeks * ProductionInterval, ++_orgs.ContractSerial );
            return;
        }
    }

    private void Withdraw( int org, ref OrganizationContract deal ) {
        var charter = Belt.Charters[org];
        if ( deal.Kind == ContractKind.Surplus ) {
            ref int stock = ref _orgs.Stock[org * OrganizationTable.CommodityCount + (int)deal.Commodity];
            stock = Math.Min( charter.Storage[(int)deal.Commodity], stock + deal.Units );
        } else _orgs.Energy[org] = Math.Min( charter.EnergyStorage, _orgs.Energy[org] + deal.Energy );
        deal = default;
    }

    private void PayBounty( int org, ref OrganizationContract deal ) {
        Energy = Math.Min( ResourceCapacity.Energy, Energy + deal.Energy );
        _orgs.Standing[org] = Math.Min( 100, _orgs.Standing[org] + deal.Standing );
        ++_orgs.ContractsPaid;
        deal = default;
    }

    // Why Sol cannot take org's contract of this kind now, or null when it can.
    internal string? ContractBlock( int org, ContractKind kind ) {
        var deal = Contract( org, kind );
        if ( deal.Kind == ContractKind.None ) return "THE OFFER IS GONE";
        return kind switch {
            ContractKind.Surplus when PlayerSpace( deal.Commodity ) == 0 =>
                deal.Commodity == Commodity.Food ? "NO ROOM IN EARTH'S PORTS" : "NO ROOM IN THE ORE STORES",
            ContractKind.Surplus when Energy < SurplusCost( deal ) => $"NEED {SurplusCost( deal ) - Energy} MORE ENERGY",
            ContractKind.Shortfall when PlayerStock( deal.Commodity ) < deal.Units =>
                $"NEED {deal.Units - PlayerStock( deal.Commodity )} MORE {(deal.Commodity == Commodity.Food ? "EXPORT FOOD" : "ORE")}",
            ContractKind.Bounty when deal.Accepted => "ALREADY TAKEN",
            _ => null
        };
    }

    // The units of a surplus lot Sol has room for, and what they cost at the lot's price.
    internal int SurplusUnits( in OrganizationContract deal ) => Math.Min( deal.Units, PlayerSpace( deal.Commodity ) );
    internal int SurplusCost( in OrganizationContract deal ) =>
        deal.Units <= 0 ? 0 : (int)(((long)deal.Energy * SurplusUnits( deal ) + deal.Units - 1) / deal.Units);

    // Takes org's contract of this kind: buys the lot, fills the request or signs up for the survey. False if blocked.
    internal bool TakeContract( int org, ContractKind kind ) {
        if ( ContractBlock( org, kind ) is not null ) return false;
        ref var deal = ref _orgs.Contracts[OrganizationStore.ContractSlot( org, kind )];
        var charter = Belt.Charters[org];
        switch ( kind ) {
            case ContractKind.Surplus: {
                // Sol takes what its stores have room for at the lot's price; the rest goes back to the organization. Its
                // accounts top out at their room, and what Sol pays beyond it goes to the inner system for wages and
                // imports, as income past the room does each week.
                int units = SurplusUnits( deal ), cost = SurplusCost( deal );
                Energy -= cost;
                _orgs.Energy[org] = Math.Min( charter.EnergyStorage, _orgs.Energy[org] + cost );
                MovePlayerStock( deal.Commodity, units );
                deal.Units -= units;
                Withdraw( org, ref deal );
                break;
            }
            case ContractKind.Shortfall:
                MovePlayerStock( deal.Commodity, -deal.Units );
                _orgs.Stock[org * OrganizationTable.CommodityCount + (int)deal.Commodity] += deal.Units;
                if ( deal.Commodity == Commodity.Food ) _orgs.Hungry[org] = 0;
                Energy = Math.Min( ResourceCapacity.Energy, Energy + deal.Energy );
                _orgs.Standing[org] = Math.Min( 100, _orgs.Standing[org] + deal.Standing );
                deal = default;
                break;
            case ContractKind.Bounty:
                deal.Accepted = true;
                break;
        }
        ++_orgs.ContractsTaken;
        return true;
    }

    // Turns a contract down: the organization takes its lot or its energy back.
    internal void DeclineContract( int org, ContractKind kind ) {
        if ( Contract( org, kind ).Kind == ContractKind.None ) return;
        Withdraw( org, ref _orgs.Contracts[OrganizationStore.ContractSlot( org, kind )] );
    }

    private void AppendContracts( Action<uint> append ) {
        foreach ( var deal in _orgs.Contracts ) {
            append( (uint)deal.Kind | (uint)deal.Commodity << 8 | (deal.Accepted ? 1u << 16 : 0) );
            append( (uint)deal.Units ); append( (uint)deal.Energy ); append( (uint)deal.Body ); append( (uint)deal.Expires ); append( (uint)deal.Serial );
        }
        append( (uint)_orgs.ContractSerial ); append( (uint)_orgs.ContractsTaken ); append( (uint)_orgs.ContractsPaid ); append( (uint)_orgs.ContractsLapsed );
    }
}
