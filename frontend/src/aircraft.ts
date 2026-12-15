/** The aircraft type as people say it, from the schedule's fleet code or the flight-data service's type code (L7). */
export const typeName = (code: string | null) =>
  !code
    ? null
    : (
        {
          CR2: 'CRJ200', CRJ2: 'CRJ200', CR7: 'CRJ700', CRJ7: 'CRJ700', CR5: 'CRJ550', CRJ5: 'CRJ550', CR9: 'CRJ900', CRJ9: 'CRJ900',
          E75: 'E175', E75L: 'E175', E75S: 'E175', E7W: 'E175', E175: 'E175', E170: 'E170',
        } as Record<string, string>
      )[code.toUpperCase()] ?? code
