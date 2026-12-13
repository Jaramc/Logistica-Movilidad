import '@testing-library/jest-dom/vitest';
import { configure } from '@testing-library/react';

// En un equipo ocupado (el CI), la primera pantalla de un archivo tarda más del segundo que se espera por defecto.
configure({ asyncUtilTimeout: 4_000 });
