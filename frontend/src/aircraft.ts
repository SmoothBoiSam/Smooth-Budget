/**
 * The aircraft type as crews say it (L13): 200, 550, 700, 900, 175, from the server's type ("CRJ550"), a CSV type or the
 * flight-data service's code. Anything else (another airline's plane) shows as it comes.
 */
export const typeName = (code: string | null) =>
  !code
    ? null
    : (
        {
          CR2: '200', CRJ2: '200', CRJ200: '200', CR5: '550', CRJ5: '550', CRJ550: '550', CR7: '700', CRJ7: '700', CRJ700: '700',
          CR9: '900', CRJ9: '900', CRJ900: '900', E75: '175', E75L: '175', E75S: '175', E7W: '175', E175: '175', E70: '170', E170: '170',
        } as Record<string, string>
      )[code.toUpperCase().replace(/[^A-Z0-9]/g, '')] ?? code
