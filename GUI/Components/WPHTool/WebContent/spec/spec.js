

const spec =
	[
		{
			"span": { 
				"name": "Load Wafer (Slot to PreAligner)",
			}
		},
		{
			"span": {
				"name": "Load Wafer (PreAligner to Arm1)",
			}
		},
		{
			"span": {
				"name": "Load Wafer (Arm1 to Stage)",
				"duration": 6986
			}
		},
		{
			"span": {
				"name": "Alignment",
				"durationMap": {
					"55": 9040,
					"65": 8640,
					"80": 8250,
					"90": 8060,
					"120": 7720,
					"160": 7500,
					"200": 7400,
					"220": 7370
				}
			}
		},
		{
			"span": {
				"name": "Lot Inspection",
				"durationMap": {
					"55": 2473400,
					"65": 1826460,
					"80": 1275870,
					"90": 1041110,
					"120": 659700,
					"160": 437370,
					"200": 328290,
					"220": 298700
				}
			}
		},
        {
			"span": {
				"name": "Wafer Inspection",
				"durationMap": {
					"55": 2452050,
					"65": 1805490,
					"80": 1255300,
					"90": 1020730,
					"120": 639660,
					"160": 417550,
					"200": 308570,
					"220": 279010
				}
			}
		},
		{
			"span": {
				"name": "Set Optics",
				"duration": 7582
			}
		},
		{
			"span": {
				"name": "AF",
				"duration": 3000
			}
		},
		{
			"span": {
				"name": "Defect Inspection run",
				"durationMap": {
					"55": 2440466,
					"65": 1801494,
					"80": 1243715,
					"90": 1009144,
					"120": 628075,
					"160": 405968,
					"200": 296992,
					"220": 267423
				}
			}
		},
		{
			"span": {
				"name": "Polling got defects",
	
			}
		},
		{
			"span": {
				"name": "Defect Processing",
			}
		},
		{
			"span": {
				"name": "Saved wafer results",
	
			}
		},
		{
			"span": {
				"name": "WPP",

			}
		},
		{
			"span": {
				"name": "Unload Wafer (Stage to Arm)",
				"duration": 5333
			}
		},
		{
			"span": {
				"name": "Unload Wafer (Arm to Foup)",
			}
		}
	]