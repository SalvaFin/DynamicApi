using Dynamic.Negocios.Domain.Entities;

namespace Dynamic.Negocios.Application.Mappings;

public static class NegocioLocationExtensions
{
    public static bool HasValidCoordinates(this Negocio negocio)
        => negocio.Latitud is >= -90 and <= 90 &&
           negocio.Longitud is >= -180 and <= 180;

    public static double DistanceKm(decimal originLatitude, decimal originLongitude, decimal destinationLatitude, decimal destinationLongitude)
    {
        const double earthRadiusKm = 6371.0088;
        double originLatRadians = ToRadians((double)originLatitude);
        double destinationLatRadians = ToRadians((double)destinationLatitude);
        double deltaLatRadians = ToRadians((double)(destinationLatitude - originLatitude));
        double deltaLonRadians = ToRadians((double)(destinationLongitude - originLongitude));

        double a = Math.Pow(Math.Sin(deltaLatRadians / 2), 2) +
            Math.Cos(originLatRadians) *
            Math.Cos(destinationLatRadians) *
            Math.Pow(Math.Sin(deltaLonRadians / 2), 2);

        a = Math.Clamp(a, 0d, 1d);
        return earthRadiusKm * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    private static double ToRadians(double degrees)
        => degrees * Math.PI / 180;
}
