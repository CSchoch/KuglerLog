
FUNCTION_BLOCK Add_Debug_Trace

	b_Publish := FALSE;
	ui_Write := Instance.Trace.ui_WriteIndex;
	b_Error := b_Enable AND (udi_CycleTime = 0 OR brsstrlen(ADR(Signals[0].str_Name)) = 0);
	b_Run := b_Enable AND NOT b_Error;

	IF b_Run AND NOT b_Active THEN
		// Neue Aufzeichnung
		udi_Recording := udi_Recording + 1;
		udi_SampleNumber := 0;
		ui_CallCount := 0;
		ui_GroupCount := 0;
		udi_LostSamples := 0;
	ELSIF NOT b_Run AND b_Active THEN
		// Angefangene Gruppe noch senden
		b_Publish := ui_GroupCount > 0;
	END_IF;
	b_Active := b_Run;

	IF b_Run THEN
		IF ui_CallCount = 0 THEN
			IF ui_GroupCount = 0 THEN
				// Neue Gruppe: Zeit der ersten Abtastung und Beschreibung der Signale
				realtime(enable := TRUE, pDTStructure := ADR(ActTime));
				Instance.Trace.Data[ui_Write].e_DataType := E_DATA;
				Instance.Trace.Data[ui_Write].tod_Time := DT_TO_TOD(DTStructure_TO_DT(ADR(ActTime))) + UINT_TO_TIME(ActTime.millisec);
				Instance.Trace.Data[ui_Write].dt_Date := DT_TO_DATE(DTStructure_TO_DT(ADR(ActTime)));
				Instance.Trace.Data[ui_Write].str_Description := str_Name;
				Instance.Trace.Data[ui_Write].i_DataType := i_Trace_DataType;

				udi_Period := udi_CycleTime;
				IF ui_Divider > 1 THEN
					udi_Period := udi_CycleTime * ui_Divider;
				END_IF;

				Instance.Trace.Data[ui_Write].aby_Data[0] := 16#4B;
				Instance.Trace.Data[ui_Write].aby_Data[1] := 16#54;
				Instance.Trace.Data[ui_Write].aby_Data[2] := 16#01;
				udi_Temp := swapUDINT(H_TO_NUDINT(udi_Recording));
				brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[4]), ADR(udi_Temp), 4);
				udi_Temp := swapUDINT(H_TO_NUDINT(udi_SampleNumber));
				brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[8]), ADR(udi_Temp), 4);
				udi_Temp := swapUDINT(H_TO_NUDINT(udi_Period));
				brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[12]), ADR(udi_Temp), 4);

				ui_SignalCount := 0;
				ui_Pos := 20;
				FOR ui_Signal := 0 TO ui_Trace_Max_Signal DO
					usi_Length := UDINT_TO_USINT(brsstrlen(ADR(Signals[ui_Signal].str_Name)));
					IF usi_Length = 0 THEN
						EXIT;
					END_IF;
					by_Temp := 16#00;
					IF Signals[ui_Signal].b_IsBit THEN
						by_Temp := 16#01;
					END_IF;
					Instance.Trace.Data[ui_Write].aby_Data[ui_Pos] := by_Temp;
					brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[ui_Pos + 1]), ADR(usi_Length), 1);
					brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[ui_Pos + 2]), ADR(Signals[ui_Signal].str_Name), usi_Length);
					ui_Pos := ui_Pos + 2 + usi_Length;
					usi_Length := UDINT_TO_USINT(brsstrlen(ADR(Signals[ui_Signal].str_Unit)));
					brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[ui_Pos]), ADR(usi_Length), 1);
					brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[ui_Pos + 1]), ADR(Signals[ui_Signal].str_Unit), usi_Length);
					ui_Pos := ui_Pos + 1 + usi_Length;
					ui_SignalCount := ui_SignalCount + 1;
				END_FOR;
				usi_Length := UINT_TO_USINT(ui_SignalCount);
				brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[3]), ADR(usi_Length), 1);
				// Niederwertiges Byte zuerst, daher genügen die ersten 2 Bytes
				udi_Temp := swapUDINT(H_TO_NUDINT(ui_Pos));
				brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[18]), ADR(udi_Temp), 2);

				// So viele Abtastungen wie Platz haben, aber mindestens eine Gruppe pro Sekunde
				ui_GroupSize := (ui_Data_Length_Pure_Data - ui_Pos) / (ui_SignalCount * 4);
				IF 1000000 / udi_Period < ui_GroupSize THEN
					ui_GroupSize := MAX(1, UDINT_TO_UINT(1000000 / udi_Period));
				END_IF;
			END_IF;

			FOR ui_Signal := 0 TO ui_SignalCount - 1 DO
				brsmemcpy(ADR(udi_Temp), ADR(Signals[ui_Signal].r_Value), 4);
				udi_Temp := swapUDINT(H_TO_NUDINT(udi_Temp));
				brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[ui_Pos]), ADR(udi_Temp), 4);
				ui_Pos := ui_Pos + 4;
			END_FOR;
			udi_SampleNumber := udi_SampleNumber + 1;
			ui_GroupCount := ui_GroupCount + 1;
			b_Publish := ui_GroupCount >= ui_GroupSize;
		END_IF;

		ui_CallCount := ui_CallCount + 1;
		IF ui_CallCount >= ui_Divider THEN
			ui_CallCount := 0;
		END_IF;
	END_IF;

	IF b_Publish THEN
		udi_Temp := swapUDINT(H_TO_NUDINT(ui_GroupCount));
		brsmemcpy(ADR(Instance.Trace.Data[ui_Write].aby_Data[16]), ADR(udi_Temp), 2);
		Instance.Trace.Data[ui_Write].ui_DataSize := ui_Pos;

		// ui_WriteIndex wird nur hier geschrieben und ui_ReadIndex nur beim Senden. Deshalb darf der
		// Baustein das Senden jederzeit unterbrechen und umgekehrt.
		ui_Next := (ui_Write + 1) MOD ui_Trace_Buffer_Size;
		IF ui_Next = Instance.Trace.ui_ReadIndex THEN
			// Puffer voll: Gruppe verwerfen, KuglerLog erkennt die Lücke an der Nummer der Abtastung
			udi_LostSamples := udi_LostSamples + ui_GroupCount;
		ELSE
			Instance.Trace.ui_WriteIndex := ui_Next;
		END_IF;
		ui_GroupCount := 0;
	END_IF;

END_FUNCTION_BLOCK
