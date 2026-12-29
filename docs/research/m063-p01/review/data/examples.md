# Representative tool output (commands run from tools/)

## bun inspect.ts alum1980 ag2020 rain_isohyets dem
```

## alum1980: 8 features, Polygon, crs=as requested (3750)
bbox 701562 2293796 728409 2315650 area km2 365.41 length km 0.0
  objectid [8/8] [995,1077,1115,1143,1160,1169,1173,1181]
  commodity [7/8] ["P"]
  st_area(shape) [8/8] [297001732.47337687,63339352.6019561,892029.8494521971,824579.9000924134,920517.1175834801,709176.0940939584,1562589.898901452,155750.93920555897]
  st_perimeter(shape) [8/8] [189964.09541970358,67115.05716531209,5107.146619398847,6131.062171180226,5917.457505229396,4078.437530149101,6336.580341088728,2060.844848292794]

## ag2020: 2 features, MultiPolygon,Polygon, crs=as requested (3750)
bbox 713133 2300486 716142 2303868 area km2 0.43 length km 0.0
  objectid [2/2] [107,108]
  crops_2020 [2/2] ["Flowers / Foliage / Landscape","Diversified Crop"]
  island [2/2] ["Lanai"]
  acreage [2/2] [10.14970016,94.87139893]
  st_area(shape) [2/2] [41074.863417746936,383934.94216789276]
  st_perimeter(shape) [2/2] [853.7276352945388,3542.2536710632935]

## rain_isohyets: 2 features, LineString, crs=as requested (3750)
bbox 709287 2300183 724206 2310697 area km2 0.00 length km 46.9
  objectid [2/2] [86,90]
  contour [2/2] [35,25]
  st_length(shape) [2/2] [7750.743015615238,39118.76831129553]

## dem 2725x2226 cell 10x-10 origin 701361.2263253774,2315849.0350888176 geoKeys {"GTModelTypeGeoKey":1,"GTRasterTypeGeoKey":1,"GTCitationGeoKey":"PCS Name = NAD83(HARN) / UTM zone 4N","GeographicTypeGeoKey":4152,"GeogCitationGeoKey":"GCS Name = NAD83(HARN)|Datum = NAD83_High_Accuracy_Reference_Network|Ellipsoid = GRS 1980|Primem = Greenwich|","GeogGeodeticDatumGeoKey":6152,"GeogPrimeMeridianGeoKey":8901,"GeogAngularUnitsGeoKey":9102,"GeogAngularUnitSizeGeoKey":0.017453292519943295,"GeogEllipsoidGeoKey":7019,"GeogSemiMajorAxisGeoKey":6378137,"GeogInvFlatteningGeoKey":298.257222101,"GeogPrimeMeridianLongGeoKey":0,"ProjectedCSTypeGeoKey":3750,"PCSCitationGeoKey":"ESRI PE String = PROJCS[\"NAD_1983_HARN_UTM_Zone_4N\",GEOGCS[\"GCS_North_American_1983_HARN\",DATUM[\"D_North_American_1983_HARN\",SPHEROID[\"GRS_1980\",6378137.0,298.257222101]],PRIMEM[\"Greenwich\",0.0],UNIT[\"Degree\",0.0174532925199433]],PROJECTION[\"Transverse_Mercator\"],PARAMETER[\"False_Easting\",500000.0],PARAMETER[\"False_Northing\",0.0],PARAMETER[\"Central_Meridian\",-159.0],PARAMETER[\"Scale_Factor\",0.9996],PARAMETER[\"Latitude_Of_Origin\",0.0],UNIT[\"Meter\",1.0]]","ProjLinearUnitsGeoKey":9001} noData null min 0 max 1030.77783203125 zeroCells 2400723 invalid 0
```

## bun sample.ts point Lānaʻihale
```
{
 "local_m": [
  21359,
  12821
 ],
 "utm3750": [
  721359,
  2302821
 ],
 "lonlat_approx": [
  -156.87311,
  20.81217
 ],
 "onLand": true,
 "elevation_m": 1030,
 "slope_deg": 5.1,
 "nearestRoad": {
  "m": 5.32962737016819,
  "label": "MUNRO TRAIL (4WD)"
 },
 "nearestStream": {
  "m": 227.75283023549014,
  "label": "Waiapaa Gl (DAR: NON-PERENNIAL; NHD treats watercourses as intermittent)"
 },
 "inside": {
  "coastline": [
   {
    "water": 0,
    "sqmi": 141.082,
    "isle": "Lanai",
    "totsqmi": 141.082
   }
  ],
  "geology": [
   {
    "id": 3698,
    "island": "Lanai",
    "volcano": "lana",
    "strat_code": 3201,
    "symbol": "Qll",
    "age_group": 12,
    "age_range": "About 1.25 to 1.51",
    "name": "Lanai Basalt",
    "name0": "",
    "unit": "Tb",
    "rock_type": "Lava flows",
    "lithology": "Pahoehoe, lesser aa",
    "volc_stage": "shield",
    "composition": "Tholeiite",
    "source": "Stearns, 1940b"
   }
  ],
  "ahupuaa": [
   {
    "ahupuaa": "Keāliaaupuni",
    "moku": "Lāhainā",
    "mokupuni": "Lānaʻi",
    "other": " ",
    "gisacres": "4727.848"
   }
  ],
  "slud": [
   {
    "ludcode": "C",
    "island": "Lanai",
    "acres": 39822.8347322
   }
  ],
  "zoning": [
   {
    "zone_code": "099",
    "zone_dist": "INT Interim",
    "cp_area": "Lanai",
    "island": "Lanai"
   }
  ],
  "soils": [
   {
    "areasymbol": "HI970",
    "spatialver": 3,
    "musym": "OOE",
    "mukey": "467961"
   }
  ],
  "alum1980": [
   {
    "commodity": ""
   }
  ],
  "lsb": [
   {
    "type": "E",
    "island": "Lanai",
    "gisacres": 62139.502066
   }
  ],
  "vegetation_general": [
   {
    "data": "032",
    "map_unit": 32,
    "code": "W:Me,nt(tf-ns)",
    "env": "W",
    "canopy_type": "Closed or Open Forest",
    "overstory": "Me,nt",
    "understory": "tf-ns",
    "modifier": ""
   }
  ],
  "vegetation_medium": [
   {
    "data": "072",
    "map_unit": 72,
    "code": "W:(mf-ns-xs)Me-xt",
    "env": "W",
    "canopy_type": "Scattered",
    "overstory": "Me-xt",
    "understory": "mf-ns-xs",
    "modifier": "",
    "degree_of_disturbance": "NX"
   }
  ],
  "moisture": [
   {
    "zone": 6,
    "moisturezone": "Moderately Wet"
   }
  ],
  "aquifers": [
   {
    "code": "50101",
    "island": "Lanai",
    "sector": "CENTRAL",
    "system": "WINDWARD",
    "sy2019_mgd": 3,
    "gwma": "no"
   }
  ],
  "watersheds": [
   {
    "wuname": "Palawai Basin",
    "wuc": "5025",
    "huc": 5025,
    "swma": 0,
    "area_sqmi": 19.813323970000003,
    "area_m2": 51316275.53256962,
    "name_hwn": "Pālāwai Basin"
   }
  ]
 }
}
```

## bun sample.ts region Pālāwai Basin 900
```
{
 "local_m": [
  16803,
  9998
 ],
 "radius_m": 900,
 "land_km2": 2.546,
 "elevation_m": [
  334,
  359
 ],
 "elevation": "200-400 m 100%",
 "slope": "0-3° (flat) 94%, 3-8° (gentle) 6%",
 "moisture": "Very Dry 100%",
 "geology": "Sand and gravel 92%, Lava flows 8%",
 "slud": "Agricultural 100%",
 "alum1980": "Pineapple 100%",
 "pineapple1937": "Pineapple 1937 100%",
 "ag2015": "not mapped / none 100%",
 "ag2020": "not mapped / none 100%",
 "lsb": "D 74%, C 18%, not mapped / none 9%",
 "alish": "Unique 100%",
 "vegetation": "not mapped / none 100%",
 "reserves": "not mapped / none 100%",
 "nearestRoad": {
  "m": 1205.5251760521528,
  "label": "MANELE ROAD"
 },
 "nearestStream": {
  "m": 481.22612041544045,
  "label": "Kalulu"
 }
}
```

## bun sample.ts point -156.9178,20.8256
```
{
 "local_m": [
  16687,
  14247
 ],
 "utm3750": [
  716687,
  2304247
 ],
 "lonlat_approx": [
  -156.9178,
  20.8256
 ],
 "onLand": true,
 "elevation_m": 499,
 "slope_deg": 2.7,
 "nearestRoad": {
  "m": 2.4117736125416736,
  "label": "8TH STREET"
 },
 "nearestStream": {
  "m": 692.9741165239134,
  "label": " (DAR: NON-PERENNIAL; NHD treats watercourses as intermittent)"
 },
 "inside": {
  "coastline": [
   {
    "water": 0,
    "sqmi": 141.082,
    "isle": "Lanai",
    "totsqmi": 141.082
   }
  ],
  "geology": [
   {
    "id": 3698,
    "island": "Lanai",
    "volcano": "lana",
    "strat_code": 3201,
    "symbol": "Qll",
    "age_group": 12,
    "age_range": "About 1.25 to 1.51",
    "name": "Lanai Basalt",
    "name0": "",
    "unit": "Tb",
    "rock_type": "Lava flows",
    "lithology": "Pahoehoe, lesser aa",
    "volc_stage": "shield",
    "composition": "Tholeiite",
    "source": "Stearns, 1940b"
   }
  ],
  "ahupuaa": [
   {
    "ahupuaa": "Kamoku",
    "moku": "Lāhainā",
    "mokupuni": "Lānaʻi",
    "other": " ",
    "gisacres": "8402.095"
   }
  ],
  "cdp": [
   {
    "geoid20": "1543700",
    "name20": "Lanai City",
    "namelsad20": "Lanai City CDP",
    "aland20": 17527175,
    "awater20": 0,
    "pop20": 3332
   }
  ],
  "slud": [
   {
    "ludcode": "U",
    "island": "Lanai",
    "acres": 937.72281047
   }
  ],
  "zoning": [
   {
    "zone_code": "360",
    "zone_dist": "B-CT Business - Country Town",
    "cp_area": "Lanai",
    "island": "Lanai"
   }
  ],
  "soils": [
   {
    "areasymbol": "HI970",
    "spatialver": 3,
    "musym": "KcB",
    "mukey": "467935"
   }
  ],
  "alum1980": [
   {
    "commodity": ""
   }
  ],
  "moisture": [
   {
    "zone": 3,
    "moisturezone": "Moderately Dry"
   }
  ],
  "aquifers": [
   {
    "code": "50102",
    "island": "Lanai",
    "sector": "CENTRAL",
    "system": "LEEWARD",
    "sy2019_mgd": 3,
    "gwma": "no"
   }
  ],
  "watersheds": [
   {
    "wuname": "Palawai Basin",
    "wuc": "5025",
    "huc": 5025,
    "swma": 0,
    "area_sqmi": 19.813323970000003,
    "area_m2": 51316275.53256962,
    "name_hwn": "Pālāwai Basin"
   }
  ]
 }
}
```
