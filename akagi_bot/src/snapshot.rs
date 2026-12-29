//! Stateless table snapshot -> observation features.
//!
//! The network's input (see [`crate::obs`]) is built from counts and flags
//! (hand, per-seat discards/melds/riichi/score, dora, winds), never from event
//! order. So a host that can only *see* the table (like the FFXIV Doman Mahjong
//! UI) can skip mjai event reconstruction entirely and describe the current
//! table in a [`Snapshot`]; this module turns it into the same [`EncInput`] the
//! trained weights expect.
//!
//! All tiles are tile34 indices (0-8 man, 9-17 pin, 18-26 sou, 27-33 honors
//! E S W N White Green Red). Seats are relative: 0 = us, then the seats in turn
//! order after us (1 = next to act after us).
//! 4-player only (Doman Mahjong is four-player).

use serde::Deserialize;

use crate::obs::{EncInput, SeatFeat};

#[derive(Debug, Clone, Default, Deserialize)]
pub struct SeatSnap {
    /// Tiles discarded by this seat, in order (tile34).
    #[serde(default)]
    pub discards: Vec<u8>,
    /// Tiles in this seat's called melds, flattened (tile34).
    #[serde(default)]
    pub melds: Vec<u8>,
    #[serde(default)]
    pub riichi: bool,
    /// Tile34 this seat discarded to declare riichi, if known.
    #[serde(default)]
    pub riichi_tile: Option<u8>,
    #[serde(default = "default_score")]
    pub score: i32,
}

fn default_score() -> i32 {
    25_000
}

#[derive(Debug, Clone, Deserialize)]
pub struct Snapshot {
    /// Our concealed hand including the drawn tile, if any (tile34 list).
    pub hand: Vec<u8>,
    /// Red fives we hold, as the tile34 of each (4, 13 or 22).
    #[serde(default)]
    pub aka: Vec<u8>,
    #[serde(default)]
    pub drawn: Option<u8>,
    /// Our waits as tile34, when tenpai.
    #[serde(default)]
    pub waits: Vec<u8>,
    #[serde(default)]
    pub is_tenpai: bool,
    /// Dora indicator tiles (tile34).
    #[serde(default)]
    pub dora: Vec<u8>,
    /// Exactly 4 entries, relative order, index 0 = us.
    pub seats: Vec<SeatSnap>,
    /// The tile just discarded that we may call (tile34), if this is a call decision.
    #[serde(default)]
    pub last_discard: Option<u8>,
    /// 0=E 1=S 2=W 3=N.
    #[serde(default)]
    pub round_wind: u8,
    /// Our seat wind: 0=E (dealer) .. 3=N.
    #[serde(default)]
    pub seat_wind: u8,
    #[serde(default)]
    pub honba: u8,
    #[serde(default)]
    pub riichi_sticks: u32,
    /// Discards made on the table so far (the net uses it as "turn progress").
    #[serde(default)]
    pub turn_count: Option<u32>,
    /// Hand index within the game (0 = East 1, 1 = East 2, ... 7 = South 4).
    #[serde(default)]
    pub kyoku: u8,
}

/// Raw 136-space tile id for the `copy`-th copy of a tile34. The red five is copy 0
/// of 5m/5p/5s (ids 16/52/88), so non-red copies of a five start at 1.
fn raw(tile34: u8, copy: u8) -> u8 {
    tile34 * 4 + copy.min(3)
}

impl Snapshot {
    pub fn to_enc_input(&self) -> Result<EncInput, String> {
        if self.seats.len() != 4 {
            return Err(format!("need 4 seats, got {}", self.seats.len()));
        }
        for t in self
            .hand
            .iter()
            .chain(&self.dora)
            .chain(&self.waits)
            .chain(self.drawn.iter())
            .chain(self.last_discard.iter())
        {
            if *t > 33 {
                return Err(format!("tile34 out of range: {t}"));
            }
        }

        // Concealed hand as raw ids: reds first (so they land on the aka ids), then plain copies.
        let mut used = [0u8; 34];
        let mut hand: Vec<u8> = Vec::with_capacity(self.hand.len());
        for &a in &self.aka {
            if !matches!(a, 4 | 13 | 22) {
                return Err(format!("aka must be 4, 13 or 22, got {a}"));
            }
            hand.push(raw(a, 0));
            used[a as usize] += 1;
        }
        let mut reds_left = [0u8; 34];
        for &a in &self.aka {
            reds_left[a as usize] += 1;
        }
        for &t in &self.hand {
            let ti = t as usize;
            if reds_left[ti] > 0 {
                reds_left[ti] -= 1; // this entry is the red five already pushed
                continue;
            }
            let is_five = matches!(t, 4 | 13 | 22);
            let copy = if is_five { used[ti].max(1) } else { used[ti] };
            hand.push(raw(t, copy));
            used[ti] += 1;
        }

        let seats: Vec<SeatFeat> = self
            .seats
            .iter()
            .map(|s| SeatFeat {
                discards: s.discards.iter().map(|&t| raw(t.min(33), 1)).collect(),
                meld_tiles: s.melds.iter().map(|&t| raw(t.min(33), 1)).collect(),
                riichi_declared: s.riichi,
                riichi_tile: s.riichi_tile.map(|t| raw(t.min(33), 1)),
                score: s.score,
                kita_count: 0,
            })
            .collect();

        let discards_total: u32 = self.seats.iter().map(|s| s.discards.len() as u32).sum();

        Ok(EncInput {
            num_players: 4,
            hand,
            drawn_tile: self.drawn.map(|t| raw(t, 1)),
            waits: self.waits.clone(),
            is_tenpai: self.is_tenpai,
            dora_indicators: self.dora.iter().map(|&t| raw(t, 1)).collect(),
            seats,
            last_discard: self.last_discard.map(|t| raw(t, 1)),
            round_wind: self.round_wind,
            seat_wind: self.seat_wind,
            honba: self.honba,
            riichi_sticks: self.riichi_sticks,
            turn_count: self.turn_count.unwrap_or(discards_total),
            is_dealer: self.seat_wind == 0,
            kyoku_index: self.kyoku,
            self_riichi: self.seats[0].riichi,
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn base() -> Snapshot {
        Snapshot {
            hand: vec![0, 1, 2, 4, 4, 13, 13, 22, 9, 10, 11, 30, 30, 31],
            aka: vec![4],
            drawn: Some(31),
            waits: vec![],
            is_tenpai: false,
            dora: vec![5],
            seats: vec![SeatSnap::default(); 4],
            last_discard: None,
            round_wind: 0,
            seat_wind: 0,
            honba: 0,
            riichi_sticks: 0,
            turn_count: None,
            kyoku: 0,
        }
    }

    #[test]
    fn red_five_maps_to_aka_id() {
        let enc = base().to_enc_input().unwrap();
        assert_eq!(enc.hand.iter().filter(|&&t| t == 16).count(), 1, "one red 5m");
        assert_eq!(enc.hand.len(), 14);
        assert_eq!(enc.encode().len(), crate::obs::channels(4) * 34);
    }

    #[test]
    fn rejects_bad_input() {
        let mut s = base();
        s.seats.truncate(3);
        assert!(s.to_enc_input().is_err());
        let mut s = base();
        s.aka = vec![3];
        assert!(s.to_enc_input().is_err());
    }
}
