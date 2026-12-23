import { flightsApi, type OvernightInfo, type OvernightInput } from './api'

// Sending a hotel back (DECISIONS.md 462): the server keeps the whole hotel as sent, so a change goes with everything else.

/** The whole hotel as the server keeps it, to send back with one thing changed. */
export function hotelInput(o: OvernightInfo): OvernightInput {
  return {
    rating: o.rating,
    hotelPhone: o.hotelPhone,
    breakfast: o.breakfast,
    breakfastTimes: o.breakfastTimes,
    breakfastRating: o.breakfastRating,
    shuttleBy: o.shuttleBy,
    shuttleName: o.shuttleName,
    shuttlePhone: o.shuttlePhone,
    microwave: o.microwave,
    microwaveWhere: o.microwaveWhere,
    fridge: o.fridge,
    gym: o.gym,
    gymEquipment: o.gymEquipment,
    pool: o.pool,
    notes: o.notes,
    lat: o.lat,
    lon: o.lon,
  }
}

/** Rate the hotel from somewhere else (the overnight on Flights' home): read it, send it back with the new rating. */
export async function rateHotel(id: string, rating: number | null) {
  const o = await flightsApi.overnight(id)
  await flightsApi.updateOvernight(id, { ...hotelInput(o), rating })
}
