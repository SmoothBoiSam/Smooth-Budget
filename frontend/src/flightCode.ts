// A flight number with its airline in front (DECISIONS.md 465): "UA5813" for 5813. One that already has letters (a
// personal flight's "DL1234") stays as it is. The airline is the one the flight is sold as, else the one set for that
// number in Flights settings, else United Express.

export function flightCode(flight: string, carrier?: string | null) {
  return /^[A-Z]/i.test(flight) ? flight.toUpperCase() : `${carrier || 'UA'}${flight}`
}
