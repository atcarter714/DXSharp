namespace FleetBattler;

// The belt organizations of the Sol campaign: the Ceres Combine and the Helix Survey Consortium each keep their own
// stores and science, work their home body once a campaign week, and take a bounded number of decisions drawn from a
// generator seeded by the campaign seed, the organization and the week, so the same campaign always plays out the same
// way. They trade food and ore with each other and with the player through the exchange, put contracts to the player
// (OrganizationContracts.cs), and press a claim they both hold until it becomes a dispute the player can mediate or
// settle for one side. Every unit and every energy point that
// changes hands in a trade leaves one store and arrives in another; production, use and spoilage are the only other
// movements. Piracy is separate: raiders never touch these books.
internal sealed partial class FleetSimulation {
    private readonly OrganizationStore _orgs = new( );
    // The seed the campaign started from; _seed itself moves on as the simulation draws from it.
    private readonly uint _campaignSeed;
    internal static OrganizationTable Belt => OrganizationCatalog.Table;

    internal bool OrganizationsActive => IsSol && FoodActive;
    internal static int OrganizationCount => OrganizationStore.Count;

    // Bodies a player ship has reached and parked at: with surveys, what Sol has seen for itself. The belt's quarrels
    // and offers wait until Sol has met one of its organizations there, so no notice names a place the player has never
    // been to.
    private ulong _reached;
    internal bool Reached( int body ) => ((_reached >> body) & 1) != 0 || Planet( body ).Surveyed;
    // Whether Sol has met org: a ship has parked at, or surveyed, its home or the claim it presses.
    internal bool MetOrganization( int org ) => OrganizationsActive &&
        (Scenario?.BeltContact == true || Reached( Belt.Charters[org].Home ) || Reached( Belt.Charters[org].Claim ));
    internal bool BeltContact => MetOrganization( 0 ) || MetOrganization( 1 );
    // Disputes that ran their course without the player and ended with one side taking the claim; read without opening
    // the books, like DisputesOpened.
    internal int ClaimsSeized => _orgs.Seized;

    private void NoteReached( ) {
        for ( int squad = 0; squad < SquadCount; ++squad )
            if ( _squads[squad].Faction == (int)FactionId.Sol && ShipCount( squad ) > 0 &&
                 EffectiveOrder( new( squad ) ) is { Body: > 0 and <= 64 and var host, Transfer.End: 0 } )
                _reached |= 1ul << (host - 1);
    }

    internal string OrganizationName( int org ) => Factions.Name( Belt.Charters[org].Faction );
    internal OrganizationCharter OrganizationCharterOf( int org ) => Belt.Charters[org];
    internal int OrganizationStock( int org, Commodity commodity ) => Orgs.Stock[org * OrganizationTable.CommodityCount + (int)commodity];
    internal int OrganizationEnergy( int org ) => Orgs.Energy[org];
    internal int OrganizationScience( int org ) => Orgs.Science[org];
    internal int OrganizationLevel( int org ) => Orgs.Level[org];
    internal int OrganizationHungryWeeks( int org ) => Orgs.Hungry[org];
    internal OrganizationAction OrganizationDecision( int org, int slot ) => Orgs.Last[org * 4 + slot];
    internal int Standing( int org ) => Orgs.Standing[org];
    internal bool HasPact( int org ) => Orgs.Pact[org];
    internal int ClaimTension => Orgs.Tension;
    internal int DisputeWeeks => Orgs.Dispute;
    internal bool DisputeOpen => Orgs.Dispute > 0;
    internal int ClaimOwner => Orgs.ClaimOwner;
    internal int OrganizationWeek => Orgs.Week;
    internal int OrganizationDecisions => Orgs.Decisions;
    internal int OrganizationTrades => Orgs.Trades;
    internal int OrganizationExchanges => Orgs.Exchanges;
    // Read without opening the books, so alerts can poll it in any game.
    internal int DisputesOpened => _orgs.Disputes;
    internal int DisputesSettled => Orgs.Settlements;
    internal int PricePercent( Commodity commodity ) => Orgs.PricePercent[(int)commodity];

    // The organization that owns body: its home, the contested claim once it is awarded, or an outpost; -1 for none.
    internal int OrganizationOwning( int body ) {
        if ( !OrganizationsActive ) return -1;
        for ( int org = 0; org < OrganizationCount; ++org )
            if ( Belt.Charters[org].Home == body ) return org;
        return body == Belt.Charters[0].Claim ? Orgs.ClaimOwner : OutpostOwner( body );
    }

    // The books, opened from the charters the first time anything asks for them.
    private OrganizationStore Orgs {
        get {
            if ( !_orgs.Open ) OpenOrganizations( );
            return _orgs;
        }
    }

    private void OpenOrganizations( ) {
        var table = Belt;
        _orgs.Open = true;
        for ( int org = 0; org < OrganizationCount; ++org ) {
            var charter = table.Charters[org];
            for ( int c = 0; c < OrganizationTable.CommodityCount; ++c )
                _orgs.Stock[org * OrganizationTable.CommodityCount + c] = charter.Opening[c];
            _orgs.Energy[org] = charter.Energy;
            _orgs.Standing[org] = table.StartStanding;
        }
        for ( int c = 0; c < OrganizationTable.CommodityCount; ++c ) _orgs.PricePercent[c] = TargetPercent( (Commodity)c );
    }

    // The price, in energy for one lot, the player pays to buy from org (ask) or receives selling to it (bid).
    internal int LotAsk( Commodity commodity, int org ) => LotPrice( commodity, org, +1 );
    internal int LotBid( Commodity commodity, int org ) => LotPrice( commodity, org, -1 );

    private int LotPrice( Commodity commodity, int org, int side ) {
        var table = Belt;
        int mid = table.BasePrice[(int)commodity] * table.Lot * Orgs.PricePercent[(int)commodity];
        int spread = Orgs.Pact[org] ? table.PactSpreadPercent : table.SpreadPercent;
        return Math.Max( 1, (int)((long)mid * (200 + side * spread) / 20_000) );
    }

    private int MidLot( Commodity commodity ) => Math.Max( 1, Belt.BasePrice[(int)commodity] * Belt.Lot * Orgs.PricePercent[(int)commodity] / 100 );

    // What org can spare of commodity: its stock above reserveWeeks of its own use.
    internal int OrganizationSurplus( int org, Commodity commodity ) =>
        Math.Max( 0, OrganizationStock( org, commodity ) - Belt.Charters[org].Use[(int)commodity] * Belt.ReserveWeeks );

    private int OrganizationSpace( int org, Commodity commodity ) =>
        Math.Max( 0, Belt.Charters[org].Storage[(int)commodity] - OrganizationStock( org, commodity ) );

    // The player's store of commodity: Earth's export food, or the faction's ore.
    private int PlayerStock( Commodity commodity ) => commodity == Commodity.Food ? _food.StockAt( Homeworld ) : Ore;
    private int PlayerSpace( Commodity commodity ) => Math.Max( 0, commodity == Commodity.Food ? FoodCapacity( Homeworld ) - _food.StockAt( Homeworld )
        : ResourceCapacity.Ore - Ore );

    private void MovePlayerStock( Commodity commodity, int amount ) {
        if ( commodity == Commodity.Food ) _food.AdjustStock( Homeworld, amount );
        else Ore += amount;
    }

    // Why the player cannot buy (or sell) a lot of commodity with org now, or null when they can.
    internal string? TradeBlock( Commodity commodity, int org, bool buy ) {
        if ( !OrganizationsActive ) return "NO EXCHANGE HERE";
        if ( (uint)org >= OrganizationCount ) return "NO SUCH ORGANIZATION";
        if ( buy ) {
            if ( OrganizationSurplus( org, commodity ) == 0 ) return "NOTHING TO SPARE";
            if ( PlayerSpace( commodity ) == 0 ) return commodity == Commodity.Food ? "EARTH'S PORTS ARE FULL" : "ORE STORES FULL";
            if ( Energy < LotAsk( commodity, org ) ) return "NOT ENOUGH ENERGY";
            if ( Orgs.Energy[org] >= Belt.Charters[org].EnergyStorage ) return "THEIR ACCOUNTS ARE FULL";
        } else {
            if ( PlayerStock( commodity ) == 0 ) return commodity == Commodity.Food ? "NO EXPORT FOOD" : "NO ORE";
            if ( OrganizationSpace( org, commodity ) == 0 ) return "THEIR STORES ARE FULL";
            if ( Orgs.Energy[org] < LotBid( commodity, org ) ) return "THEY CANNOT PAY";
            if ( Energy >= ResourceCapacity.Energy ) return "ENERGY STORES FULL";
        }
        return null;
    }

    // Buys up to one lot of commodity from org at its ask; returns the units bought.
    internal int BuyLot( Commodity commodity, int org ) {
        if ( TradeBlock( commodity, org, buy: true ) is not null ) return 0;
        int lot = Belt.Lot, ask = LotAsk( commodity, org );
        int units = Math.Min( lot, Math.Min( OrganizationSurplus( org, commodity ), PlayerSpace( commodity ) ) );
        units = Math.Min( units, Energy * lot / ask );
        units = Math.Min( units, (Belt.Charters[org].EnergyStorage - Orgs.Energy[org]) * lot / ask );
        if ( units <= 0 ) return 0;
        int cost = (ask * units + lot - 1) / lot;
        if ( Orgs.Energy[org] + cost > Belt.Charters[org].EnergyStorage ) return 0;
        Energy -= cost;
        Orgs.Energy[org] += cost;
        Orgs.Stock[org * OrganizationTable.CommodityCount + (int)commodity] -= units;
        MovePlayerStock( commodity, units );
        Traded( commodity, org, units );
        return units;
    }

    // Sells up to one lot of commodity to org at its bid; returns the units sold.
    internal int SellLot( Commodity commodity, int org ) {
        if ( TradeBlock( commodity, org, buy: false ) is not null ) return 0;
        int lot = Belt.Lot, bid = LotBid( commodity, org );
        int units = Math.Min( lot, Math.Min( PlayerStock( commodity ), OrganizationSpace( org, commodity ) ) );
        units = Math.Min( units, Orgs.Energy[org] * lot / bid );
        units = Math.Min( units, (ResourceCapacity.Energy - Energy) * lot / bid );
        if ( units <= 0 ) return 0;
        int proceeds = bid * units / lot;
        Orgs.Energy[org] -= proceeds;
        Energy += proceeds;
        Orgs.Stock[org * OrganizationTable.CommodityCount + (int)commodity] += units;
        MovePlayerStock( commodity, -units );
        Traded( commodity, org, -units );
        return units;
    }

    // A player trade moves the price by impactPercent per unit (up for a purchase, down for a sale) and earns standing.
    private void Traded( Commodity commodity, int org, int units ) {
        ref int price = ref _orgs.PricePercent[(int)commodity];
        price = Math.Clamp( price + units * Belt.ImpactPercent, Belt.MinPercent, Belt.MaxPercent );
        _orgs.Standing[org] = Math.Min( 100, _orgs.Standing[org] + Belt.TradeGain );
        ++_orgs.Trades;
    }

    // Why the player cannot mediate the open dispute now, or null.
    internal string? MediationBlock( ) => !OrganizationsActive ? "NO EXCHANGE HERE" : !DisputeOpen ? "NO DISPUTE"
        : Energy < Belt.MediateCost ? "NOT ENOUGH ENERGY" : null;

    // Pays for mediation: the claim stays shared, tension clears, and both organizations think better of the player.
    internal bool Mediate( ) {
        if ( MediationBlock( ) is not null ) return false;
        Energy -= Belt.MediateCost;
        for ( int org = 0; org < OrganizationCount; ++org ) _orgs.Standing[org] = Math.Min( 100, _orgs.Standing[org] + Belt.MediateGain );
        CloseDispute( );
        return true;
    }

    // Settles the open dispute for org: it is awarded the claim, and the other side holds it against the player.
    internal bool BackClaim( int org ) {
        if ( !OrganizationsActive || !DisputeOpen || (uint)org >= OrganizationCount ) return false;
        _orgs.ClaimOwner = org;
        _orgs.Standing[org] = Math.Min( 100, _orgs.Standing[org] + Belt.BackGain );
        _orgs.Standing[1 - org] = Math.Max( 0, _orgs.Standing[1 - org] - Belt.BackGain );
        CloseDispute( );
        return true;
    }

    private void CloseDispute( ) {
        _orgs.Dispute = 0;
        _orgs.Tension = 0;
        ++_orgs.Settlements;
    }

    internal string? PactBlock( int org ) => !OrganizationsActive || (uint)org >= OrganizationCount ? "NO EXCHANGE HERE"
        : Orgs.Pact[org] ? "PACT SIGNED" : DisputeOpen ? "DISPUTE OPEN" : Orgs.Standing[org] < Belt.PactStanding ? "STANDING TOO LOW" : null;

    // Signs a trade pact with org, which narrows its spread for the rest of the campaign.
    internal bool ProposePact( int org ) {
        if ( PactBlock( org ) is not null ) return false;
        _orgs.Pact[org] = true;
        return true;
    }

    private void AdvanceOrganizations( ) {
        if ( !OrganizationsActive ) return;
        if ( Tick % 30 == 0 ) NoteReached( );
        if ( (Tick + 1) % ProductionInterval == 0 ) SettleOrganizations( );
    }

    // One campaign week: a dispute left open since last week costs the player standing with both sides; each
    // organization works its home and feeds its people, then takes its decisions; and the exchange prices drift toward
    // what the stores call for.
    private void SettleOrganizations( ) {
        var orgs = Orgs;
        var table = Belt;
        int week = ++orgs.Week;
        if ( orgs.Dispute > 0 ) {
            ++orgs.Dispute;
            for ( int org = 0; org < OrganizationCount; ++org ) orgs.Standing[org] = Math.Max( 0, orgs.Standing[org] - table.DisputeLoss );
            // Left alone long enough, the side with the deeper accounts takes the claim and the quarrel ends without Sol.
            if ( orgs.Dispute > table.SettleWeeks ) {
                orgs.ClaimOwner = orgs.Energy[1] > orgs.Energy[0] ? 1 : 0;
                ++orgs.Seized;
                CloseDispute( );
            }
        }
        SiegeOutposts( );
        if ( ExpansionActive ) CollectCharterIncome( );
        for ( int org = 0; org < OrganizationCount; ++org ) Produce( org );
        SettleContracts( );
        for ( int org = 0; org < OrganizationCount; ++org ) {
            ulong state = DecisionSeed( org, week );
            orgs.Last.AsSpan( org * 4, 4 ).Clear( );
            for ( int slot = 0; slot < table.MaxActions; ++slot ) orgs.Last[org * 4 + slot] = Decide( org, ref state );
        }
        for ( int c = 0; c < OrganizationTable.CommodityCount; ++c ) {
            ref int price = ref orgs.PricePercent[c];
            int target = TargetPercent( (Commodity)c ), step = (target - price) * table.DriftPercent / 100;
            price = Math.Clamp( price + (step != 0 ? step : Math.Sign( target - price )), table.MinPercent, table.MaxPercent );
        }
    }

    private void Produce( int org ) {
        var table = Belt;
        var charter = table.Charters[org];
        int bonus = 100 + _orgs.Level[org] * table.LevelBonusPercent;
        int outposts = System.Numerics.BitOperations.PopCount( _orgs.Outposts[org] );
        for ( int c = 0; c < OrganizationTable.CommodityCount; ++c ) {
            ref int stock = ref _orgs.Stock[org * OrganizationTable.CommodityCount + c];
            stock += charter.Output[c] * bonus / 100 + charter.OutpostOutput[c] * outposts;
            int use = charter.Use[c], eaten = Math.Min( stock, use );
            stock = Math.Min( stock - eaten, charter.Storage[c] );
            if ( c == (int)Commodity.Food ) _orgs.Hungry[org] = eaten < use ? _orgs.Hungry[org] + 1 : 0;
        }
        _orgs.Energy[org] = Math.Min( charter.EnergyStorage, _orgs.Energy[org] + charter.EnergyIncome );
        _orgs.Science[org] += charter.Science + charter.OutpostScience * outposts;
    }

    // One seeded decision. The weights follow the organization's situation: it trades when it runs below its reserve of
    // something the other can spare, presses the claim while it does not hold it, researches when it can afford to, and
    // sends a claim ship out when it has the energy and a world it wants is still free.
    private OrganizationAction Decide( int org, ref ulong state ) {
        var table = Belt;
        int other = 1 - org;
        int trade = TradeNeed( org, other, out _ ) >= 0 ? 50 : 0;
        int press = _orgs.Dispute == 0 && _orgs.ClaimOwner != org ? 25 : 0;
        int research = _orgs.Science[org] >= table.ResearchCost && _orgs.Level[org] < table.MaxLevel ? 25 : 0;
        int expand = CanExpand( org ) ? table.Expansion.Weight : 0;
        const int idle = 20;
        int roll = (int)(Next( ref state ) % (ulong)(trade + press + research + expand + idle));
        ++_orgs.Decisions;
        if ( (roll -= trade) < 0 ) {
            TradeBetween( org, other );
            return OrganizationAction.Trade;
        }
        if ( (roll -= press) < 0 ) {
            _orgs.Tension = Math.Min( table.TensionLimit, _orgs.Tension + table.TensionStep );
            // The claim turns into a dispute only once Sol has met the belt; until then it stays a quarrel between them.
            if ( _orgs.Tension >= table.TensionLimit && BeltContact ) {
                _orgs.Dispute = 1;
                ++_orgs.Disputes;
            }
            return OrganizationAction.Press;
        }
        if ( (roll -= research) < 0 ) {
            _orgs.Science[org] -= table.ResearchCost;
            ++_orgs.Level[org];
            return OrganizationAction.Research;
        }
        if ( (roll -= expand) < 0 && SendClaimShip( org ) ) return OrganizationAction.Expand;
        return OrganizationAction.Idle;
    }

    // The commodity org most needs from other (it is under its reserve and other has a surplus), or -1. Trade between
    // the two halts while their dispute is open.
    private int TradeNeed( int org, int other, out int units ) {
        units = 0;
        if ( _orgs.Dispute > 0 ) return -1;
        int best = -1;
        for ( int c = 0; c < OrganizationTable.CommodityCount; ++c ) {
            var commodity = (Commodity)c;
            int reserve = Belt.Charters[org].Use[c] * Belt.ReserveWeeks;
            int need = Math.Min( reserve - OrganizationStock( org, commodity ), Math.Min( OrganizationSurplus( other, commodity ), OrganizationSpace( org, commodity ) ) );
            need = Math.Min( need, Belt.Lot * 2 );
            if ( need > units ) {
                units = need;
                best = c;
            }
        }
        return best;
    }

    // org buys what it needs from other at the exchange's mid price, as far as its energy goes and other's accounts hold.
    private void TradeBetween( int org, int other ) {
        int c = TradeNeed( org, other, out int units );
        if ( c < 0 ) return;
        int lot = Belt.Lot, mid = MidLot( (Commodity)c );
        units = Math.Min( units, Math.Min( _orgs.Energy[org], Belt.Charters[other].EnergyStorage - _orgs.Energy[other] ) * lot / mid );
        if ( units <= 0 ) return;
        int cost = (mid * units + lot - 1) / lot;
        if ( cost > _orgs.Energy[org] || _orgs.Energy[other] + cost > Belt.Charters[other].EnergyStorage ) return;
        _orgs.Energy[org] -= cost;
        _orgs.Energy[other] += cost;
        _orgs.Stock[org * OrganizationTable.CommodityCount + c] += units;
        _orgs.Stock[other * OrganizationTable.CommodityCount + c] -= units;
        ++_orgs.Exchanges;
    }

    // Base price when the organizations hold targetWeeks of their combined use, scaled inversely with what they hold.
    private int TargetPercent( Commodity commodity ) {
        int held = 0, use = 0;
        for ( int org = 0; org < OrganizationCount; ++org ) {
            held += _orgs.Stock[org * OrganizationTable.CommodityCount + (int)commodity];
            use += Belt.Charters[org].Use[(int)commodity];
        }
        long target = 100L * use * Belt.TargetWeeks / Math.Max( 1, held );
        return (int)Math.Clamp( target, Belt.MinPercent, Belt.MaxPercent );
    }

    private ulong DecisionSeed( int org, int week ) =>
        ((ulong)_campaignSeed << 32 | Belt.Salt) ^ (ulong)(org + 1) * 0x9E3779B97F4A7C15UL ^ (ulong)week * 0xD1B54A32D192ED03UL;

    // SplitMix64.
    private static ulong Next( ref ulong state ) {
        ulong z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    private void AppendOrganizations( Action<uint> append ) {
        if ( !OrganizationsActive ) return;
        _ = Orgs;
        foreach ( int value in _orgs.Stock ) append( (uint)value );
        for ( int org = 0; org < OrganizationCount; ++org ) {
            append( (uint)_orgs.Energy[org] ); append( (uint)_orgs.Science[org] ); append( (uint)_orgs.Level[org] );
            append( (uint)_orgs.Hungry[org] ); append( (uint)_orgs.Standing[org] ); append( _orgs.Pact[org] ? 1u : 0u );
        }
        foreach ( int value in _orgs.PricePercent ) append( (uint)value );
        append( (uint)_orgs.Tension ); append( (uint)_orgs.Dispute ); append( (uint)_orgs.ClaimOwner ); append( (uint)_orgs.Week );
        append( (uint)_orgs.Decisions ); append( (uint)_orgs.Trades ); append( (uint)_orgs.Exchanges ); append( (uint)_orgs.Seized );
        append( (uint)_reached ); append( (uint)(_reached >> 32) );
        AppendExpansion( append );
        AppendContracts( append );
    }
}
