import { describe, it, expect } from 'vitest';
import type { FieldErrors } from 'react-hook-form';
import type { PlanillaFormData } from '../schemas/planillaSchema';
import { ApiError } from '../../../api/types';
import { erroresDeFechas, resumirErrores } from './erroresFormulario';

const error = { type: 'too_small', message: 'requerido' };

describe('resumirErrores', () => {
  it('lleva a "Datos del Viaje" si falta el origen aunque también fallen los gastos', () => {
    const errores = { origen: error, detalleGastos: error } as unknown as FieldErrors<PlanillaFormData>;
    expect(resumirErrores(errores)).toEqual({ pestana: 'viaje', campos: ['Origen', 'Renglones de gastos'] });
  });

  it('se queda en gastos si solo fallan los renglones', () => {
    const errores = { detalleGastos: [{ concepto: error }] } as unknown as FieldErrors<PlanillaFormData>;
    expect(resumirErrores(errores)).toEqual({ pestana: 'gastos', campos: ['Renglones de gastos'] });
  });
});

describe('erroresDeFechas', () => {
  it('lleva los errores de fecha del servidor al campo, sin importar mayúsculas en la clave', () => {
    const e = new ApiError({
      status: 422, title: 'Error de validación', detail: '',
      fieldErrors: { FechaFinal: ['La fecha final de la planilla (19/06/2026) es anterior al inicio del viaje (01/11/2026).'], origen: ['x'] },
    });
    expect(erroresDeFechas(e)).toEqual([
      { campo: 'fechaFinal', mensaje: 'La fecha final de la planilla (19/06/2026) es anterior al inicio del viaje (01/11/2026).' },
    ]);
  });

  it('no devuelve nada si el error no es de fechas', () => {
    expect(erroresDeFechas(new Error('red'))).toEqual([]);
    expect(erroresDeFechas(new ApiError({ status: 500, title: 'x', detail: '' }))).toEqual([]);
  });
});
